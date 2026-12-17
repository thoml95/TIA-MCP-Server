using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Connection;
using Siemens.Engineering.HW;
using Siemens.Engineering.Upload;
using Siemens.Engineering.Upload.Configurations;

namespace TiaOpennessMcp.Tia
{
    // Station upload from a CPU into the open project (TIA Portal Openness V21, "Uploading PLC device"):
    // StationUploadProvider.StationUpload uploads hardware, software and files of the station at an address and adds
    // it to the project as a new station. The CPU is only read; the project gets the new station (save it afterwards).
    public partial class TiaManager
    {
        public PlcUploadResult UploadStation(PlcUploadRequest request)
        {
            EnsureProjectOpen();
            StationUploadProvider provider = _project!.GetService<StationUploadProvider>()
                ?? throw new InvalidOperationException("The project offers no StationUploadProvider.");
            ConnectionConfiguration configuration = provider.Configuration;

            var result = new PlcUploadResult();

            // Without a PG/PC interface: only list the connection paths, nothing goes online.
            if (string.IsNullOrWhiteSpace(request.PcInterface))
            {
                foreach (ConfigurationMode mode in configuration.Modes)
                {
                    var modeInfo = new PlcDownloadMode { Name = mode.Name };
                    foreach (ConfigurationPcInterface pc in mode.PcInterfaces)
                        modeInfo.PcInterfaces.Add(new PlcDownloadPcInterface { Name = pc.Name, Number = pc.Number });
                    result.AvailableModes.Add(modeInfo);
                }
                result.Status = "paths_listed";
                result.Note = "Nothing was uploaded. Call again with pc_interface and address.";
                return result;
            }
            if (string.IsNullOrWhiteSpace(request.Address))
                throw new ArgumentException("address (IP address of the CPU) is required for an upload.");

            var path = ResolveConnectionPath(configuration, request.ConnectionMode, request.PcInterface!,
                request.PcInterfaceNumber, null, targetRequired: false);
            ConfigurationAddress address = path.PcInterface.Addresses.Create(request.Address!.Trim());
            result.ConnectionPath = $"{path.Mode.Name} / {path.PcInterface.Name} ({path.PcInterface.Number}) / {request.Address!.Trim()}";

            PlcDownloadRefusedException? refusal = null;
            void Pre(UploadConfiguration c)
            {
                var entry = new PlcDownloadConfigurationEntry { Phase = "pre", Type = c.GetType().Name, Message = SafeUploadMessage(c) };
                result.Configurations.Add(entry);
                try
                {
                    entry.Action = AnswerUpload(c, request);
                }
                catch (PlcDownloadRefusedException ex)
                {
                    entry.Action = "refused: " + ex.Message;
                    refusal = ex;
                    throw;
                }
            }

            Console.Error.WriteLine($"[TiaManager] Uploading station at {request.Address} via {path.Mode.Name} / {path.PcInterface.Name}...");
            var tls = new OnlineLegitimationScope(configuration, request.TrustCertificate);
            result.OnlineQuestions = tls.Questions;
            try
            {
                UploadResult upload;
                using (tls)
                    upload = provider.StationUpload(address, Pre);
                result.State = upload.State.ToString();
                result.ErrorCount = upload.ErrorCount;
                result.WarningCount = upload.WarningCount;
                CollectUploadMessages(upload.Messages, result.Messages, 0);

                Device? station = upload.UploadedStation;
                if (station != null)
                {
                    result.UploadedStation = station.Name;
                    foreach (DeviceItem item in station.DeviceItems)
                        result.DeviceItems.Add(item.Name);
                }
                result.Status = upload.State == UploadResultState.Error || station == null ? "error" : "uploaded";
                result.Note = station != null
                    ? "The station was added to the project. Save the project (tia_save_project) to keep it."
                    : "TIA Portal returned no uploaded station.";
            }
            catch (Exception ex) when (refusal != null || ex is EngineeringDelegateInvocationException)
            {
                result.Status = "refused";
                result.Note = (refusal?.Message ?? ex.Message) + " The upload was cancelled; the project is unchanged.";
            }
            catch (EngineeringTargetInvocationException ex) when (tls.CertificateNotTrusted)
            {
                result.Status = "refused";
                result.Note = tls.RefusalNote() + " Nothing was uploaded. (TIA Portal: " + DescribeEngineeringException(ex) + ")";
            }
            catch (EngineeringTargetInvocationException ex)
            {
                result.Status = "error";
                result.Note = "TIA Portal aborted the upload: " + DescribeEngineeringException(ex) +
                    " If a station or CPU with the same name already exists in this project, TIA Portal cannot add the uploaded one; upload into another project.";
            }
            return result;
        }

        private static string AnswerUpload(UploadConfiguration c, PlcUploadRequest r)
        {
            switch (c)
            {
                case UploadMissingProducts missing:
                    missing.CurrentSelection = r.UploadMissingProducts
                        ? UploadMissingProductsSelections.TryUpload
                        : UploadMissingProductsSelections.NoAction;
                    return missing.CurrentSelection.ToString();
                case UploadPasswordConfiguration password:
                    if (string.IsNullOrEmpty(r.AccessPassword))
                        throw new PlcDownloadRefusedException($"The CPU asks for a password ({c.GetType().Name}). Pass access_password, or upload in TIA Portal.");
                    password.SetPassword(ToSecureString(r.AccessPassword!));
                    return "password set";
                case UploadSelectionConfiguration _:
                    throw new PlcDownloadRefusedException($"Unhandled upload question {c.GetType().Name}; refusing rather than guessing.");
                default:
                    return "info only";
            }
        }

        private static string SafeUploadMessage(UploadConfiguration c)
        {
            try { return c.Message ?? ""; }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return ""; }
        }

        private static void CollectUploadMessages(UploadResultMessageComposition? messages, List<PlcDownloadMessage> list, int depth)
        {
            if (messages == null)
                return;
            foreach (UploadResultMessage message in messages)
            {
                list.Add(new PlcDownloadMessage
                {
                    Depth = depth,
                    DateTime = message.DateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    State = message.State.ToString(),
                    Message = message.Message
                });
                if (message.Messages != null && message.Messages.Count > 0)
                    CollectUploadMessages(message.Messages, list, depth + 1);
            }
        }
    }

    public class PlcUploadRequest
    {
        public string? ConnectionMode { get; set; }
        public string? PcInterface { get; set; }
        public int PcInterfaceNumber { get; set; } = 1;
        public string? Address { get; set; }
        public string? AccessPassword { get; set; }
        public bool UploadMissingProducts { get; set; } = true;
        public bool TrustCertificate { get; set; }
    }

    public class PlcUploadResult
    {
        // paths_listed | refused | error | uploaded
        public string Status { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ConnectionPath { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? State { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? UploadedStation { get; set; }
        public List<string> DeviceItems { get; set; } = new List<string>();
        public List<PlcDownloadConfigurationEntry> Configurations { get; set; } = new List<PlcDownloadConfigurationEntry>();
        public List<PlcDownloadMessage> Messages { get; set; } = new List<PlcDownloadMessage>();
        public List<PlcDownloadMode> AvailableModes { get; set; } = new List<PlcDownloadMode>();
        public List<PlcOnlineQuestion> OnlineQuestions { get; set; } = new List<PlcOnlineQuestion>();
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Note { get; set; }
    }
}
