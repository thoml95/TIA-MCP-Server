using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaOpennessMcp.Tia
{
    /// <summary>What a SIMATIC SD .s7dcl document declares: one block or one PLC data type.</summary>
    public sealed class SdDeclarationInfo
    {
        // "OB", "FB", "FC", "DB" or "UDT".
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        // True when the header pragmas carry S7_Safety := "TRUE" (fail-safe block).
        public bool IsSafety { get; set; }
    }

    /// <summary>
    /// Pure helpers for tia_import_sd_block (no Siemens types, testable offline).
    /// </summary>
    public static class SimaticSdLogic
    {
        private static readonly Regex LineCommentRegex = new Regex(@"//[^\r\n]*", RegexOptions.Compiled);
        private static readonly Regex BlockCommentRegex = new Regex(@"\(\*.*?\*\)", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex StringLiteralRegex = new Regex(@"'(?:[^'$]|\$.)*'", RegexOptions.Compiled);

        private static readonly Regex BlockDeclarationRegex = new Regex(
            @"^[ \t]*(?<kind>ORGANIZATION_BLOCK|FUNCTION_BLOCK|FUNCTION|DATA_BLOCK)[ \t]+(?:""(?<quoted>[^""\r\n]+)""|(?<ident>[A-Za-z_][A-Za-z0-9_]*))",
            RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private static readonly Regex TypeDeclarationRegex = new Regex(
            @"^[ \t]*TYPE\b\s*(?:\{[^}]*\}\s*)?(?:""(?<quoted>[^""\r\n]+)""|(?<ident>[A-Za-z_][A-Za-z0-9_]*))\s*(?:\{[^}]*\}\s*)?:",
            RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private static readonly Regex SafetyPragmaRegex = new Regex(
            @"S7_Safety\s*:=\s*""\s*TRUE\s*""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Reads the declared object from a .s7dcl document. Throws ArgumentException unless the document declares
        /// exactly one ORGANIZATION_BLOCK, FUNCTION_BLOCK, FUNCTION, DATA_BLOCK or TYPE.
        /// </summary>
        public static SdDeclarationInfo ParseDeclaration(string? declaration)
        {
            if (string.IsNullOrWhiteSpace(declaration))
                throw new ArgumentException("The .s7dcl document is empty.");

            string text = declaration!.TrimStart('\uFEFF');
            text = BlockCommentRegex.Replace(text, string.Empty);
            text = LineCommentRegex.Replace(text, string.Empty);
            text = StringLiteralRegex.Replace(text, "''");

            MatchCollection blocks = BlockDeclarationRegex.Matches(text);
            MatchCollection types = TypeDeclarationRegex.Matches(text);
            int count = blocks.Count + types.Count;
            if (count != 1)
            {
                throw new ArgumentException(
                    $"A .s7dcl document must declare exactly one ORGANIZATION_BLOCK, FUNCTION_BLOCK, FUNCTION, DATA_BLOCK or TYPE; found {count}.");
            }

            Match match = blocks.Count == 1 ? blocks[0] : types[0];
            string name = match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["ident"].Value;
            string kind = blocks.Count == 1 ? KindOf(match.Groups["kind"].Value) : "UDT";

            // Header pragmas: everything before the declaration keyword (the leading { ... } block).
            string header = text.Substring(0, match.Index);
            return new SdDeclarationInfo
            {
                Kind = kind,
                Name = name.Trim(),
                IsSafety = SafetyPragmaRegex.IsMatch(header)
            };
        }

        private static string KindOf(string keyword)
        {
            switch (keyword.ToUpperInvariant())
            {
                case "ORGANIZATION_BLOCK": return "OB";
                case "FUNCTION_BLOCK": return "FB";
                case "FUNCTION": return "FC";
                default: return "DB";
            }
        }

        /// <summary>Maps the server's block type names (OB, FB, FC, GlobalDB, InstanceDB) to the .s7dcl kinds.</summary>
        public static string KindOfBlockType(string? blockType)
        {
            switch ((blockType ?? "").Trim())
            {
                case "OB": return "OB";
                case "FB": return "FB";
                case "FC": return "FC";
                case "GlobalDB":
                case "InstanceDB":
                case "ArrayDB":
                    return "DB";
                default: return blockType ?? "";
            }
        }

        /// <summary>
        /// Null when the import may run, else the reason it is refused. Fail-safe objects are never written,
        /// know-how protected objects cannot be replaced, OBs need allow_ob (SIMATIC SD does not keep the OB type),
        /// and an existing object of another kind is not replaced.
        /// </summary>
        public static string? CheckImportAllowed(
            SdDeclarationInfo declaration,
            bool allowOb,
            bool exists,
            string? existingKind,
            string? existingLanguage,
            bool? existingKnowHowProtected)
        {
            if (declaration.IsSafety)
                return $"'{declaration.Name}' is a fail-safe object (S7_Safety pragma); this server only reads safety programs and never writes them.";
            if (exists && (existingLanguage ?? "").StartsWith("F_", StringComparison.OrdinalIgnoreCase))
                return $"The existing '{declaration.Name}' is a fail-safe object ({existingLanguage}); this server only reads safety programs and never writes them.";
            if (exists && existingKnowHowProtected == true)
                return $"The existing '{declaration.Name}' is know-how protected and cannot be replaced.";
            if (exists && !string.IsNullOrEmpty(existingKind) && !string.Equals(existingKind, declaration.Kind, StringComparison.OrdinalIgnoreCase))
                return $"The existing '{declaration.Name}' is a {existingKind}, the document declares a {declaration.Kind}; delete or rename the existing object first.";
            if (declaration.Kind == "OB" && !allowOb)
                return $"'{declaration.Name}' is an organization block. SIMATIC SD does not keep the OB type and number: TIA Portal imports every OB as a program cycle OB with an automatic number. " +
                       "Pass allow_ob: true to import it anyway, or use tia_import_block (SimaticML) / tia_import_scl_block, which keep the OB type.";
            return null;
        }

        /// <summary>Returns "fail", "skip" or "activate" for the inactive_cultures parameter.</summary>
        public static string NormalizeInactiveCultures(string? value)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "":
                case "fail":
                    return "fail";
                case "skip":
                    return "skip";
                case "activate":
                    return "activate";
                default:
                    throw new ArgumentException($"inactive_cultures '{value}' is not supported; use fail, skip or activate.");
            }
        }

        public const string DefaultSdFormat = "SimaticSD";

        /// <summary>The requested format if TIA Portal offers it, else the offered format that names SIMATIC SD.</summary>
        public static string PickSdFormat(IReadOnlyList<string> offered, string? requested, string typeName)
        {
            if (!string.IsNullOrWhiteSpace(requested))
            {
                string? match = offered.FirstOrDefault(f => string.Equals(f, requested!.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
                if (offered.Count == 0) return requested!.Trim();
                throw new ArgumentException($"export_format '{requested}' is not offered for '{typeName}'. Offered: {string.Join(", ", offered)}.");
            }
            // TIA Portal V21 names the format "SimaticSD". A global library opened read-only may list no formats;
            // the export is then tried with that name.
            if (offered.Count == 0) return DefaultSdFormat;
            string? sd = offered.FirstOrDefault(f => f.IndexOf("SimaticSD", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? offered.FirstOrDefault(f => f.IndexOf("SIMATIC SD", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? offered.FirstOrDefault(f => f.IndexOf("s7dcl", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? offered.FirstOrDefault(f => f.Replace(" ", "").IndexOf("SD", StringComparison.Ordinal) >= 0);
            if (sd != null) return sd;
            throw new InvalidOperationException($"TIA Portal offers no SIMATIC SD format for library type '{typeName}'. Offered: {string.Join(", ", offered)}; pass one as export_format.");
        }
    }
}
