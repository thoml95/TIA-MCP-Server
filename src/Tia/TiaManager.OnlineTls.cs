using System;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using Siemens.Engineering.Connection;
using Siemens.Engineering.Online;
using Siemens.Engineering.Online.Configurations;
using Siemens.Engineering.Online.Security;

namespace TiaOpennessMcp.Tia
{
    // Answers TIA Portal's online-legitimation questions ("Supporting secure S7 communication TLS"): an S7-1500 with
    // firmware 2.9+ talks TLS, and when TIA cannot verify the CPU certificate (typically a device that is not in the
    // project yet, as in an upload) it asks whether to trust it. Without an answer the connection fails.
    // The certificate is trusted only when the caller allowed it; every question is reported with the certificate data.
    public partial class TiaManager
    {
        // TIA Portal often puts the useful reason into an inner exception; collect the whole chain without repeats.
        internal static string DescribeEngineeringException(Exception ex)
        {
            var parts = new List<string>();
            for (Exception? current = ex; current != null && parts.Count < 6; current = current.InnerException)
            {
                string text = (current.Message ?? "").Trim();
                if (text.Length > 0 && !parts.Exists(p => p.Contains(text)))
                    parts.Add(text);
            }
            return string.Join(" | ", parts);
        }

        internal sealed class OnlineLegitimationScope : IDisposable
        {
            private readonly ConnectionConfiguration _configuration;
            private readonly OnlineConfigurationDelegate _handler;
            private readonly bool _trustCertificate;
            private bool _attached;

            public List<PlcOnlineQuestion> Questions { get; } = new List<PlcOnlineQuestion>();
            public bool CertificateNotTrusted { get; private set; }

            public OnlineLegitimationScope(ConnectionConfiguration configuration, bool trustCertificate)
            {
                _configuration = configuration;
                _trustCertificate = trustCertificate;
                _handler = Handle;
                try
                {
                    _configuration.OnlineLegitimation += _handler;
                    _attached = true;
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    Console.Error.WriteLine($"[TiaManager] OnlineLegitimation handler not attached: {ex.Message}");
                }
            }

            private void Handle(OnlineConfiguration configuration)
            {
                var question = new PlcOnlineQuestion { Type = configuration?.GetType().Name ?? "" };
                try
                {
                    if (configuration is TlsVerificationConfiguration tls)
                    {
                        question.PlcName = tls.PlcName ?? "";
                        question.Info = tls.VerificationInfo ?? "";
                        foreach (VerificationCertificate certificate in tls.Certificates)
                        {
                            X509Certificate2? x509 = certificate.Certificate;
                            if (x509 != null)
                                question.Certificates.Add($"{x509.Subject} | issuer {x509.Issuer} | valid {x509.NotBefore:yyyy-MM-dd} to {x509.NotAfter:yyyy-MM-dd} | SHA-1 {x509.Thumbprint}");
                        }
                        if (_trustCertificate)
                        {
                            tls.CurrentSelection = TlsVerificationConfigurationSelection.Trusted;
                            question.Action = "Trusted (trust_certificate true)";
                        }
                        else
                        {
                            CertificateNotTrusted = true;
                            question.Action = "not trusted (trust_certificate false)";
                        }
                    }
                    else
                    {
                        question.Action = "not handled";
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    question.Action = "error: " + ex.Message;
                }
                Questions.Add(question);
            }

            public string RefusalNote() =>
                "TIA Portal could not verify the TLS certificate of the CPU and the certificate was not trusted. " +
                "Check the certificate in OnlineQuestions (subject, issuer, SHA-1 thumbprint) against the CPU, then call again with trust_certificate true.";

            public void Dispose()
            {
                if (!_attached)
                    return;
                try { _configuration.OnlineLegitimation -= _handler; }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
                _attached = false;
            }
        }
    }

    public class PlcOnlineQuestion
    {
        public string Type { get; set; } = "";
        public string PlcName { get; set; } = "";
        public string Info { get; set; } = "";
        public List<string> Certificates { get; set; } = new List<string>();
        public string Action { get; set; } = "";
    }
}
