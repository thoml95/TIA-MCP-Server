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
        // True when an S7_Safety pragma outside comments says "TRUE" (fail-safe block).
        public bool IsSafety { get; set; }
    }

    /// <summary>
    /// Pure helpers for tia_import_sd_block (no Siemens types, testable offline).
    /// </summary>
    public static class SimaticSdLogic
    {

        private static readonly Regex BlockDeclarationRegex = new Regex(
            @"^[ \t]*(?<kind>ORGANIZATION_BLOCK|FUNCTION_BLOCK|FUNCTION|DATA_BLOCK)[ \t]+(?:""(?<quoted>[^""\r\n]+)""|(?<ident>[A-Za-z_][A-Za-z0-9_]*))",
            RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private static readonly Regex TypeDeclarationRegex = new Regex(
            @"^[ \t]*TYPE\b\s*(?:\{[^}]*\}\s*)?(?:""(?<quoted>[^""\r\n]+)""|(?<ident>[A-Za-z_][A-Za-z0-9_]*))\s*(?:\{[^}]*\}\s*)?:",
            RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

        // Every S7_Safety pragma outside comments; the value must be a double-quoted TRUE or FALSE.
        private static readonly Regex SafetyKeywordRegex = new Regex(@"\bS7_Safety\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SafetyAssignmentRegex = new Regex(
            @"\GS7_Safety\s*:=\s*""\s*(?<value>TRUE|FALSE)\s*""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Reads the declared object from a .s7dcl document. Throws ArgumentException unless the document declares
        /// exactly one ORGANIZATION_BLOCK, FUNCTION_BLOCK, FUNCTION, DATA_BLOCK or TYPE, and when the document cannot be
        /// classified reliably as standard or fail-safe (unterminated comment or literal, S7_Safety without a TRUE/FALSE value).
        /// </summary>
        public static SdDeclarationInfo ParseDeclaration(string? declaration)
        {
            if (string.IsNullOrWhiteSpace(declaration))
                throw new ArgumentException("The .s7dcl document is empty.");

            string text = MaskCommentsAndStrings(declaration!.TrimStart('\uFEFF'));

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

            return new SdDeclarationInfo
            {
                Kind = kind,
                Name = name.Trim(),
                IsSafety = DetectSafety(text)
            };
        }

        private enum ScanState { Code, LineComment, ParenComment, SlashComment, SingleQuoted, DoubleQuoted }

        /// <summary>
        /// Deterministic scanner for the comment and literal syntax of SIMATIC SD / SCL: // line comments, (* *) and /* */
        /// block comments (not nested), '...' string literals with $ escapes ($' $$ $N ...) and "..." quoted names and
        /// pragma values (no escapes). Comment text and the inside of '...' literals are replaced by spaces of the same
        /// length (line breaks are kept), so offsets, lines and token boundaries stay as they were; "..." text is kept.
        /// A comment marker inside a literal, a quoted name or another comment opens nothing. An unterminated block
        /// comment, literal or quoted name throws ArgumentException: such a document cannot be classified reliably.
        /// </summary>
        public static string MaskCommentsAndStrings(string text)
        {
            var output = new char[text.Length];
            ScanState state = ScanState.Code;
            int openedAt = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                bool lineBreak = c == '\r' || c == '\n';
                switch (state)
                {
                    case ScanState.Code:
                        if (c == '/' && next == '/') { state = ScanState.LineComment; output[i] = ' '; output[++i] = ' '; }
                        else if (c == '(' && next == '*') { state = ScanState.ParenComment; openedAt = i; output[i] = ' '; output[++i] = ' '; }
                        else if (c == '/' && next == '*') { state = ScanState.SlashComment; openedAt = i; output[i] = ' '; output[++i] = ' '; }
                        else if (c == '\'') { state = ScanState.SingleQuoted; openedAt = i; output[i] = c; }
                        else if (c == '"') { state = ScanState.DoubleQuoted; openedAt = i; output[i] = c; }
                        else output[i] = c;
                        break;
                    case ScanState.LineComment:
                        if (lineBreak) { state = ScanState.Code; output[i] = c; }
                        else output[i] = ' ';
                        break;
                    case ScanState.ParenComment:
                    case ScanState.SlashComment:
                        char close = state == ScanState.ParenComment ? ')' : '/';
                        if (c == '*' && next == close) { state = ScanState.Code; output[i] = ' '; output[++i] = ' '; }
                        else output[i] = lineBreak ? c : ' ';
                        break;
                    case ScanState.SingleQuoted:
                        if (lineBreak) throw Unclassifiable("a string literal opened at line " + LineOf(text, openedAt) + " is not closed on its line");
                        if (c == '$' && next != '\0' && next != '\r' && next != '\n') { output[i] = ' '; output[++i] = ' '; }
                        else if (c == '\'') { state = ScanState.Code; output[i] = c; }
                        else output[i] = ' ';
                        break;
                    case ScanState.DoubleQuoted:
                        if (lineBreak) throw Unclassifiable("a quoted name or pragma value opened at line " + LineOf(text, openedAt) + " is not closed on its line");
                        if (c == '"') state = ScanState.Code;
                        output[i] = c;
                        break;
                }
            }
            if (state == ScanState.ParenComment || state == ScanState.SlashComment)
                throw Unclassifiable("the block comment opened at line " + LineOf(text, openedAt) + " is not closed");
            if (state == ScanState.SingleQuoted || state == ScanState.DoubleQuoted)
                throw Unclassifiable("the literal opened at line " + LineOf(text, openedAt) + " is not closed");
            return new string(output);
        }

        // True when any S7_Safety pragma outside comments says TRUE. Any S7_Safety outside comments whose value is not
        // a double-quoted TRUE or FALSE makes the document unclassifiable (ArgumentException), so it is never imported.
        private static bool DetectSafety(string maskedText)
        {
            bool safety = false;
            foreach (Match keyword in SafetyKeywordRegex.Matches(maskedText))
            {
                Match assignment = SafetyAssignmentRegex.Match(maskedText, keyword.Index);
                if (!assignment.Success)
                    throw Unclassifiable("the S7_Safety pragma at line " + LineOf(maskedText, keyword.Index) + " has no double-quoted TRUE or FALSE value");
                if (string.Equals(assignment.Groups["value"].Value, "TRUE", StringComparison.OrdinalIgnoreCase)) safety = true;
            }
            return safety;
        }

        private static ArgumentException Unclassifiable(string reason) =>
            new ArgumentException("The .s7dcl document cannot be classified reliably as standard or fail-safe: " + reason + ". Nothing was imported.");

        private static int LineOf(string text, int index)
        {
            int line = 1;
            for (int i = 0; i < index && i < text.Length; i++) if (text[i] == '\n') line++;
            return line;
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

        /// <summary>
        /// Null when a writing SIMATIC SD import may start, else the reason it is refused: the import is only atomic when
        /// it runs inside a TIA Portal project transaction, so without one nothing is written. A dry run only reads.
        /// </summary>
        public static string? CheckWriteTransaction(bool dryRun, bool inProjectTransaction) =>
            dryRun || inProjectTransaction
                ? null
                : "tia_import_sd_block writes only inside a TIA Portal project transaction, so that a failed import or a failed check after it leaves the project unchanged. " +
                  "No transaction is active: attach to TIA Portal with tia_connect and keep \"useTransactions\": true in the \"tia\" section of config.json (dry_run works without). Nothing was imported.";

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
