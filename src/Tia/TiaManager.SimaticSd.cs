using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

namespace TiaOpennessMcp.Tia
{
    // SIMATIC SD (V21 Openness "Exporting and importing blocks in SIMATIC SD format"): PlcBlock.ExportAsDocuments and
    // PlcType.ExportAsDocuments write one .s7dcl (code, interface, properties) and, when the object has multilingual
    // comments, one .s7res (YAML texts per culture). Read-only here: tia_get_block_code format 'sd' and
    // tia_export_project_files block_format 'sd'/'both'.
    public partial class TiaManager
    {
        internal const string SdDeclarationExtension = ".s7dcl";
        internal const string SdResourceExtension = ".s7res";

        internal sealed class SimaticSdExport
        {
            public string Declaration { get; set; } = "";
            public string? Resources { get; set; }
            public string State { get; set; } = "";
            public List<string> Messages { get; } = new List<string>();
        }

        /// <summary>Exports one block or PLC data type as SIMATIC SD documents into a temp folder and reads them back.</summary>
        internal static SimaticSdExport ExportSimaticSd(PlcBlock? block, PlcType? type)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "tia_mcp_sd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                Dictionary<string, string> files = RunSdExport(block, type, new DirectoryInfo(tempDir), "export", out SimaticSdExport result);
                if (!files.TryGetValue(SdDeclarationExtension, out string? declarationPath))
                    throw new InvalidOperationException("SIMATIC SD export wrote no .s7dcl file." + FormatSdMessages(result.Messages));
                result.Declaration = File.ReadAllText(declarationPath);
                if (files.TryGetValue(SdResourceExtension, out string? resourcePath))
                    result.Resources = File.ReadAllText(resourcePath);
                return result;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Runs ExportAsDocuments and returns the written files keyed by lower-case extension (.s7dcl, .s7res).
        /// Throws when TIA Portal reports Failure; PartialSuccess messages are kept in result.Messages.
        /// </summary>
        private static Dictionary<string, string> RunSdExport(PlcBlock? block, PlcType? type, DirectoryInfo directory, string baseName, out SimaticSdExport result)
        {
            if (block == null && type == null) throw new ArgumentNullException(nameof(block));
            string name = block != null ? block.Name : type!.Name;
            DocumentExportResult export = block != null
                ? block.ExportAsDocuments(directory, baseName)
                : type!.ExportAsDocuments(directory, baseName);

            result = new SimaticSdExport { State = export.State.ToString() };
            // A successful export only says "The export was successful."; keep messages for PartialSuccess and Failure.
            foreach (DocumentResultMessage message in export.State == DocumentResultState.Success ? Enumerable.Empty<DocumentResultMessage>() : export.Messages.Cast<DocumentResultMessage>())
            {
                if (!string.IsNullOrWhiteSpace(message.Message)) result.Messages.Add(message.Message.Trim());
                if (result.Messages.Count >= 50) break;
            }
            if (export.State == DocumentResultState.Failure)
                throw new InvalidOperationException($"SIMATIC SD export of '{name}' failed." + FormatSdMessages(result.Messages));

            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IEnumerable<FileInfo> exported = export.ExportedDocuments ?? Enumerable.Empty<FileInfo>();
            foreach (FileInfo file in exported.Concat(directory.GetFiles()))
            {
                string extension = file.Extension.ToLowerInvariant();
                if ((extension == SdDeclarationExtension || extension == SdResourceExtension) && File.Exists(file.FullName) && !files.ContainsKey(extension))
                    files[extension] = file.FullName;
            }
            return files;
        }

        private static string FormatSdMessages(IReadOnlyCollection<string> messages) =>
            messages.Count == 0 ? "" : " TIA Portal: " + string.Join(" | ", messages.Take(10));

        /// <summary>
        /// Exports a block or type as SIMATIC SD into the export tree (targetBase is the full path without extension).
        /// Each document is copied only when its content differs. Returns (extension, changed) per written document.
        /// </summary>
        private List<(string Extension, bool Changed, List<string> Messages)> ExportSdToTree(PlcBlock? block, PlcType? type, string targetBase)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "tia_mcp_sd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                Dictionary<string, string> files = RunSdExport(block, type, new DirectoryInfo(tempDir), "export", out SimaticSdExport result);
                if (!files.ContainsKey(SdDeclarationExtension))
                    throw new InvalidOperationException("SIMATIC SD export wrote no .s7dcl file." + FormatSdMessages(result.Messages));
                var written = new List<(string, bool, List<string>)>();
                foreach (string extension in new[] { SdDeclarationExtension, SdResourceExtension })
                {
                    if (!files.TryGetValue(extension, out string? source)) continue;
                    string target = targetBase + extension;
                    string content = File.ReadAllText(source);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    bool changed = !(File.Exists(target) && File.ReadAllText(target) == content);
                    if (changed) File.WriteAllText(target, content, new UTF8Encoding(false));
                    written.Add((extension, changed, result.Messages));
                }
                return written;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
