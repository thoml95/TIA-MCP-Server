using System;
using System.Collections.Generic;
using System.IO;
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
        // True when an S7_Safety attribute (key position in an attribute block, outside comments) says "TRUE" (fail-safe object).
        public bool IsSafety { get; set; }
    }

    /// <summary>
    /// Reads of the object a SIMATIC SD import created or replaced (TIA Portal in production, a test double offline).
    /// Required reads throw or return null on failure; optional reads return null.
    /// </summary>
    public sealed class SdPostCheckAccess
    {
        // The object TIA Portal reported as imported (null: none reported).
        public Func<object?> Reported { get; set; } = () => null;
        // Name lookup in the PLC; only used for a new object, never when an existing object was replaced.
        public Func<object?> FindImported { get; set; } = () => null;
        public Func<object, bool?> ReadConsistent { get; set; } = o => null;
        public Func<object, int?> ReadNumber { get; set; } = o => null;
        public Func<object, string?> ReadLanguage { get; set; } = o => null;
        public Func<object, bool> IsOb { get; set; } = o => false;
        public Func<object, string?> ReadObType { get; set; } = o => null;
        public Func<object, string> KindOf { get; set; } = o => "";
        // The other blocks of the given kind in the PLC: name and number (null when the number cannot be read).
        public Func<object, string, IEnumerable<KeyValuePair<string, int?>>> OtherBlocksOfKind { get; set; } = (o, kind) => new KeyValuePair<string, int?>[0];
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

        // True when any S7_Safety attribute says TRUE. Only a key position counts: inside an attribute block { ... },
        // right after its "{" or after a ";", and outside comments, '...' literals and "..." names or values (so a block
        // named "S7_Safety" or a comment value mentioning it is plain text). A key without a double-quoted TRUE or FALSE
        // value, an S7_Safety elsewhere inside an attribute block, and unbalanced braces make the document
        // unclassifiable (ArgumentException), so it is never imported.
        private static bool DetectSafety(string maskedText)
        {
            string keys = MaskQuotedNames(maskedText);
            var depth = new int[keys.Length + 1];
            int level = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                depth[i] = level;
                if (keys[i] == '{') level++;
                else if (keys[i] == '}')
                {
                    if (level == 0) throw Unclassifiable("a '}' at line " + LineOf(keys, i) + " closes no attribute block");
                    level--;
                }
            }
            if (level != 0) throw Unclassifiable("an attribute block '{' is not closed");

            bool safety = false, standard = false;
            foreach (Match keyword in SafetyKeywordRegex.Matches(keys))
            {
                if (depth[keyword.Index] == 0) continue; // an identifier in the code or the interface, not an attribute
                int before = keyword.Index - 1;
                while (before >= 0 && char.IsWhiteSpace(keys[before])) before--;
                if (before < 0 || (keys[before] != '{' && keys[before] != ';'))
                    throw Unclassifiable("S7_Safety at line " + LineOf(keys, keyword.Index) + " is inside an attribute block but not an attribute name");
                Match assignment = SafetyAssignmentRegex.Match(maskedText, keyword.Index);
                if (!assignment.Success)
                    throw Unclassifiable("the S7_Safety pragma at line " + LineOf(maskedText, keyword.Index) + " has no double-quoted TRUE or FALSE value");
                if (string.Equals(assignment.Groups["value"].Value, "TRUE", StringComparison.OrdinalIgnoreCase)) safety = true;
                else standard = true;
            }
            if (safety && standard) throw Unclassifiable("S7_Safety is set to both TRUE and FALSE");
            return safety;
        }

        // Replaces the text between double quotes by spaces (the quotes stay), keeping offsets. Expects comments and
        // '...' literals already masked, so every remaining '"' opens or closes a quoted name or value.
        private static string MaskQuotedNames(string maskedText)
        {
            var output = maskedText.ToCharArray();
            bool inside = false;
            for (int i = 0; i < output.Length; i++)
            {
                if (output[i] == '"') inside = !inside;
                else if (inside && output[i] != '\r' && output[i] != '\n') output[i] = ' ';
            }
            return new string(output);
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
        /// Classifies an existing object from its own SIMATIC SD declaration: true for fail-safe (S7_Safety), false for
        /// standard, null when the declaration cannot be read or classified (error says why). PLC data types have no
        /// programming language that tells a fail-safe type apart, so their declaration is the evidence.
        /// </summary>
        public static bool? ClassifyExistingSafety(Func<string> readDeclaration, out string? error)
        {
            error = null;
            try
            {
                return ParseDeclaration(readDeclaration()).IsSafety;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Null when the import may run, else the reason it is refused. Fail-safe objects are never written (an existing
        /// object whose safety status is unknown neither), know-how protected objects cannot be replaced, OBs need
        /// allow_ob (SIMATIC SD does not keep the OB type), and an existing object of another kind is not replaced.
        /// </summary>
        public static string? CheckImportAllowed(
            SdDeclarationInfo declaration,
            bool allowOb,
            bool exists,
            string? existingKind,
            string? existingLanguage,
            bool? existingKnowHowProtected,
            bool? existingSafety = false,
            string? existingSafetyError = null)
        {
            if (declaration.IsSafety)
                return $"'{declaration.Name}' is a fail-safe object (S7_Safety pragma); this server only reads safety programs and never writes them.";
            if (exists && (existingLanguage ?? "").StartsWith("F_", StringComparison.OrdinalIgnoreCase))
                return $"The existing '{declaration.Name}' is a fail-safe object ({existingLanguage}); this server only reads safety programs and never writes them.";
            if (exists && existingSafety == true)
                return $"The existing '{declaration.Name}' is a fail-safe object (S7_Safety); this server only reads safety programs and never writes them.";
            if (exists && existingKnowHowProtected == true)
                return $"The existing '{declaration.Name}' is know-how protected and cannot be replaced.";
            if (exists && existingSafety == null)
                return $"It could not be established whether the existing '{declaration.Name}' is a fail-safe object ({existingSafetyError ?? "unknown"}), so it is not replaced.";
            if (exists && !string.IsNullOrEmpty(existingKind) && !string.Equals(existingKind, declaration.Kind, StringComparison.OrdinalIgnoreCase))
                return $"The existing '{declaration.Name}' is a {existingKind}, the document declares a {declaration.Kind}; delete or rename the existing object first.";
            if (declaration.Kind == "OB" && !allowOb)
                return $"'{declaration.Name}' is an organization block. SIMATIC SD does not keep the OB type and number: TIA Portal imports every OB as a program cycle OB with an automatic number. " +
                       "Pass allow_ob: true to import it anyway, or use tia_import_block (SimaticML) / tia_import_scl_block, which keep the OB type.";
            return null;
        }

        /// <summary>
        /// Null when a writing SIMATIC SD import may start, else the reason it is refused: the import is only atomic when
        /// it runs inside a TIA Portal project transaction that belongs to the attached project, so without one nothing is
        /// written. A dry run only reads.
        /// </summary>
        public static string? CheckWriteTransaction(bool dryRun, bool inProjectTransaction, bool transactionForThisProject = true)
        {
            if (dryRun) return null;
            if (!inProjectTransaction)
                return "tia_import_sd_block writes only inside a TIA Portal project transaction, so that a failed import or a failed check after it leaves the project unchanged. " +
                       "No transaction is active: attach to TIA Portal with tia_connect and keep \"useTransactions\": true in the \"tia\" section of config.json (dry_run works without). Nothing was imported.";
            if (!transactionForThisProject)
                return "The open TIA Portal project transaction does not belong to the attached project, so tia_import_sd_block refuses to write. Nothing was imported.";
            return null;
        }

        /// <summary>
        /// Runs the mandatory checks after a writing SIMATIC SD import and fills the result. The imported object must be
        /// found, its IsConsistent state must be read and, for blocks, its number. A failed or empty read throws
        /// InvalidOperationException naming the object and the check, so the surrounding transaction rolls back. The OB
        /// type and the number collision check are optional: when they cannot be read the result says so in Warnings
        /// instead of reporting them as fine.
        /// </summary>
        public static void ApplySdPostChecks(SdImportResult result, bool isType, string plcName, SdPostCheckAccess access)
        {
            string name = result.Name;
            object? reported = access.Reported();
            // A replaced object must be the one TIA Portal reported: a name lookup would find the previous object too.
            if (reported == null && result.ReplacesExisting)
                throw new InvalidOperationException($"Post-import check failed for '{name}': TIA Portal did not report the replaced object as imported, so it cannot be told apart from the previous object. The import is rolled back.");
            object imported = reported ?? access.FindImported()
                ?? throw new InvalidOperationException($"Post-import check failed: '{name}' was not found after the SIMATIC SD import. The import is rolled back.");
            bool consistent = RequiredPostCheck(() => access.ReadConsistent(imported), name, "the consistency state (IsConsistent)");
            result.IsConsistent = consistent;
            if (!isType)
            {
                int number = RequiredPostCheck(() => access.ReadNumber(imported), name, "the block number");
                result.Number = number;
                result.ProgrammingLanguage = access.ReadLanguage(imported);
                if (access.IsOb(imported))
                {
                    result.ObType = access.ReadObType(imported);
                    if (result.ObType == null) result.Warnings.Add($"The OB type of '{name}' could not be read after the import; check it in TIA Portal.");
                }
                if (result.PreviousNumber != null && result.PreviousNumber != number)
                    result.Warnings.Add($"Block number changed from {result.PreviousNumber} to {number}.");

                string kind = access.KindOf(imported);
                var sameNumber = new List<string>();
                var unreadable = new List<string>();
                try
                {
                    foreach (KeyValuePair<string, int?> other in access.OtherBlocksOfKind(imported, kind))
                    {
                        if (other.Value == null) unreadable.Add(other.Key);
                        else if (other.Value == number) sameNumber.Add(other.Key);
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    result.Warnings.Add($"The {kind} number collision check could not be run ({ex.Message}); it is not known whether number {number} is used twice.");
                }
                if (sameNumber.Count > 0)
                    result.Warnings.Add($"{kind} number {number} is also used by {string.Join(", ", sameNumber)}; change the number (or the S7_BlockNumber pragma) before compiling.");
                if (unreadable.Count > 0)
                    result.Warnings.Add($"The {kind} number collision check is incomplete: the number of {string.Join(", ", unreadable.Take(10))} could not be read.");
                if (result.PreviousObType != null && result.ObType != null && !string.Equals(result.PreviousObType, result.ObType, StringComparison.Ordinal))
                    result.Warnings.Add($"OB type changed from {result.PreviousObType} to {result.ObType}; SIMATIC SD does not keep the OB type.");
            }
            if (!consistent)
                result.Warnings.Add(isType
                    ? $"'{name}' is inconsistent after the import; run tia_compile with type_name '{name}'."
                    : $"'{name}' is inconsistent after the import; run tia_compile for PLC '{plcName}'.");
            result.Imported = true;
        }

        private static T RequiredPostCheck<T>(Func<T?> read, string name, string what) where T : struct
        {
            T? value;
            try
            {
                value = read();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                throw new InvalidOperationException($"Post-import check failed for '{name}': {what} could not be read ({ex.Message}). The import is rolled back.", ex);
            }
            return value ?? throw new InvalidOperationException($"Post-import check failed for '{name}': {what} returned no value. The import is rolled back.");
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

        /// <summary>
        /// Picks the PLC that gets the test instance of tia_create_library_type_from_sd. Without plc_name only a project
        /// with exactly one PLC is accepted (the device order must never choose the write target); a name that is not
        /// found or matches several PLCs is refused. Returns the index into names, so equal names keep their object.
        /// </summary>
        public static int SelectLibraryPlcIndex(IReadOnlyList<string> names, string? requested)
        {
            if (names.Count == 0)
                throw new InvalidOperationException("No PLC software found in the current project.");
            if (string.IsNullOrWhiteSpace(requested))
            {
                if (names.Count == 1) return 0;
                throw new ArgumentException($"plc_name is required when the project has several PLCs ({string.Join(", ", names)}). Nothing was created.");
            }

            string wanted = requested!.Trim();
            int found = -1;
            for (int i = 0; i < names.Count; i++)
            {
                if (!string.Equals(names[i], wanted, StringComparison.OrdinalIgnoreCase)) continue;
                if (found >= 0) throw new ArgumentException($"plc_name '{wanted}' is ambiguous: several PLCs have this name. Nothing was created.");
                found = i;
            }
            if (found < 0) throw new InvalidOperationException($"PLC software '{wanted}' was not found in the project. Nothing was created.");
            return found;
        }

        /// <summary>
        /// release_version of tia_create_library_type_from_sd, checked before anything is created. Null when release is
        /// off or no number is given (TIA Portal's number is used); a leading V and spaces are accepted.
        /// </summary>
        public static Version? ParseLibraryReleaseVersion(bool release, string? value)
        {
            if (!release || string.IsNullOrWhiteSpace(value)) return null;
            if (!Version.TryParse(value!.Trim().TrimStart('V', 'v').Trim(), out Version? number))
                throw new ArgumentException($"release_version '{value}' is not a version number such as 1.0.0. Nothing was created.");
            return number;
        }

        /// <summary>
        /// The SIMATIC SD document base name from file_name: dots in the name are kept ("Pump.v2"), at most one
        /// trailing .s7dcl is removed, and a path or invalid file name is refused.
        /// </summary>
        public static string LibraryDocumentBaseName(string? value)
        {
            string name = (value ?? "").Trim();
            if (name.Length > 0 && (Path.IsPathRooted(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.Contains("/") || name.Contains("\\")))
                throw new ArgumentException("file_name must be a document name without a path.");
            if (name.EndsWith(TiaManager.SdDeclarationExtension, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - TiaManager.SdDeclarationExtension.Length);
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..")
                throw new ArgumentException("file_name must contain a document name (without extension).");
            return name;
        }

        /// <summary>The .s7dcl and .s7res paths TIA Portal reads for directory and file_name (from LibrarySdSource).</summary>
        public static string[] LibraryDocumentPaths(string directory, string? fileName)
        {
            LibrarySdSource source = LibrarySdSource.FromFile(directory, fileName);
            return new[] { source.DeclarationPath, source.ResourcePath };
        }

        /// <summary>
        /// Null when a library write may start, else the reason it is refused: creating, replacing, releasing or deleting
        /// library type versions is only undone on failure inside a TIA Portal project transaction of the attached project.
        /// </summary>
        public static string? CheckLibraryWriteTransaction(string tool, bool inProjectTransaction, bool transactionForThisProject)
        {
            if (!inProjectTransaction)
                return $"{tool} changes the project library only inside a TIA Portal project transaction, so that a failed step leaves the library unchanged. " +
                       "No transaction is active: attach to TIA Portal with tia_connect and keep \"useTransactions\": true in the \"tia\" section of config.json. Nothing was changed.";
            if (!transactionForThisProject)
                return $"The open TIA Portal project transaction does not belong to the attached project, so {tool} refuses to write. Nothing was changed.";
            return null;
        }

        private static readonly string[] LibraryImportFailureMarkers =
        {
            "import failed", "could not be generated", "syntax error", "import fehlgeschlagen", "konnte nicht erzeugt", "syntaxfehler"
        };

        /// <summary>
        /// The first CreateFromDocuments message that says the import did not work, or null. TIA Portal V21 can return
        /// Warning (not an error) with "Syntax Error", "Import failed ..." and "The instance could not be generated."
        /// while still creating a broken version, so these messages fail the call.
        /// </summary>
        public static string? LibraryImportFailure(IEnumerable<string> messages)
        {
            foreach (string message in messages)
                foreach (string marker in LibraryImportFailureMarkers)
                    if (message.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                        return message;
            return null;
        }

        /// <summary>
        /// Reads one dependency count for tia_delete_library_type. A failing read is a blocker (version, source and
        /// error) and returns null, so an unknown count can never let a delete through.
        /// </summary>
        public static int? ReadLibraryDependencyCount(Func<int> read, string version, string source, ICollection<string> blockers)
        {
            try { return read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                blockers.Add($"V{version}: {source} could not be checked ({ex.Message})");
                return null;
            }
        }

        /// <summary>Adds the blockers from the Dependents and MasterCopiesContainingInstances of one version.</summary>
        public static void AddLibraryDependencyBlockers(string version, Func<int> dependents, Func<int> masterCopies, ICollection<string> blockers)
        {
            int? users = ReadLibraryDependencyCount(dependents, version, "Dependents", blockers);
            if (users > 0) blockers.Add($"V{version} is used by {users} other type version(s)");
            int? copies = ReadLibraryDependencyCount(masterCopies, version, "MasterCopiesContainingInstances", blockers);
            if (copies > 0) blockers.Add($"V{version} has instances in {copies} master cop(ies)");
        }

        /// <summary>Discarding the only version also deletes its test instance; that needs delete_test_instance.</summary>
        public static void AddDiscardTestInstanceBlocker(string version, string plcName, int instanceCount, bool deleteTestInstance, ICollection<string> blockers)
        {
            if (instanceCount > 0 && !deleteTestInstance)
                blockers.Add($"V{version} is the only version, so discarding it deletes the type and its test instance in PLC '{plcName}'; pass delete_test_instance true to allow that");
        }

        /// <summary>
        /// End of tia_delete_library_type: any blocker refuses the call (also in a dry run), a dry run returns without
        /// calling mutate, and Deleted is set only after mutate (Delete or Discard) returned.
        /// </summary>
        public static LibraryTypeDeleteResult FinishLibraryDelete(LibraryTypeDeleteResult result, IReadOnlyCollection<string> blockers, string action, bool dryRun, Action mutate)
        {
            result.Blockers.Clear();
            result.Blockers.AddRange(blockers);
            if (blockers.Count > 0)
                throw new InvalidOperationException($"'{result.TypeName}' was not deleted: " + string.Join("; ", blockers.Take(10)) + ".");
            result.Action = action;
            result.DryRun = dryRun;
            if (dryRun) return result;
            mutate();
            result.Deleted = true;
            return result;
        }

        /// <summary>The requested format if TIA Portal offers it, else the offered format that names SIMATIC SD.</summary>
        /// <summary>True for the SIMATIC SD export format (V21: "SimaticSD"), false for SimaticML, SCL, UDT and others.</summary>
        public static bool IsSdFormat(string? format) =>
            !string.IsNullOrEmpty(format) &&
            (format!.IndexOf("SimaticSD", StringComparison.OrdinalIgnoreCase) >= 0 || format.IndexOf("SIMATIC SD", StringComparison.OrdinalIgnoreCase) >= 0 ||
             format.IndexOf("s7dcl", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>True when a transfer state name says the transfer failed (Error, Failure, Failed).</summary>
        public static bool IsFailedTransferState(string? state) =>
            !string.IsNullOrEmpty(state) &&
            (state!.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 || state.IndexOf("Fail", StringComparison.OrdinalIgnoreCase) >= 0);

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
