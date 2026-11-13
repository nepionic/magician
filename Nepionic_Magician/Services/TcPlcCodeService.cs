using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.VisualStudio.Shell;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using TCatSysManagerLib;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// POU/GVL/DUT creation and code get/set. POUs/GVLs/DUTs live under the "&lt;name&gt; Project"
    /// node - the same node TcSysManagerService.LookupPlcProjectNodeAsync resolves for
    /// TcPlcService's ITcPlcOnline login/run operations (confirmed empirically: CreateChild against
    /// the shallower TIPC instance node itself fails with "Unspecific error ... 0x98510001" for both
    /// GVLs and POUs). Resolves fresh every call rather than caching - LookupTreeItem is cheap, and
    /// each call here is naturally one-shot (create, or a single get/set).
    ///
    /// Subtype integers (604/602/603/615/610/611/612/613) have no backing enum anywhere in
    /// TCatSysManagerLib (confirmed via reflection) - they come from the untrusted PS module as a
    /// starting point only. ItemSubTypeName on every create response is the in-band way to verify
    /// them empirically instead of trusting them blindly.
    /// </summary>
    internal sealed class TcPlcCodeService
    {
        private readonly TcSysManagerService _sysManagerService;

        public TcPlcCodeService(TcSysManagerService sysManagerService)
        {
            _sysManagerService = sysManagerService;
        }

        /// <summary>
        /// Splits a '/'-delimited relative path and walks it from <paramref name="root"/>, resolving
        /// each segment via LookupChild. Used for GET/PUT (locate an existing item) - throws
        /// FOLDER_NOT_FOUND on any missing segment rather than the old ResolveFolder's silent
        /// fallback to the project root (a real bug: after a folder is renamed/moved, every
        /// subsequent GET/PUT against its old name used to silently search the wrong place).
        /// <paramref name="defaultFolderName"/> is used when <paramref name="folderPath"/> is
        /// omitted/blank, preserving the original single-conventional-folder behavior as the default.
        /// </summary>
        /// <summary>
        /// LookupChild throws rather than returning null on a miss for at least some node types
        /// (confirmed live testing this session - the project-root-level lookup for an
        /// always-present "DUTs" folder threw "Child not found 'DUTs'!" instead of returning null,
        /// matching the same behavior TryLinkPouToTask above already had to work around for task
        /// nodes). Treat any exception here as "not found" uniformly rather than trusting a null
        /// return, which may never actually happen in practice.
        /// </summary>
        private static ITcSmTreeItem TryLookupChild(ITcSmTreeItem parent, string name)
        {
            try
            {
                return parent.LookupChild(name);
            }
            catch
            {
                return null;
            }
        }

        private static ITcSmTreeItem ResolveFolderPath(ITcSmTreeItem root, string folderPath, string defaultFolderName)
        {
            string effectivePath = string.IsNullOrWhiteSpace(folderPath) ? defaultFolderName : folderPath;
            if (string.IsNullOrWhiteSpace(effectivePath))
            {
                return root;
            }

            ITcSmTreeItem current = root;
            foreach (string segment in effectivePath.Split('/').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                ITcSmTreeItem next = TryLookupChild(current, segment);
                if (next == null)
                {
                    throw new ApiException($"Folder '{segment}' not found under '{current.PathName}'.", "FOLDER_NOT_FOUND");
                }

                current = next;
            }

            return current;
        }

        /// <summary>
        /// Same relative-path walk as <see cref="ResolveFolderPath"/>, but for POST creates: any
        /// missing segment is auto-created as a folder (subtype 601, TREEITEMTYPE_PLCFOLDER) instead
        /// of throwing - mkdir-p semantics. This is what replaces ResolveFolder's silent
        /// fallback-to-root: omitting FolderPath now resolves (and creates, if necessary) the real
        /// conventional folder instead of silently misplacing the new item at the project root.
        /// </summary>
        private static ITcSmTreeItem ResolveOrCreateFolderPath(ITcSmTreeItem root, string folderPath, string defaultFolderName)
        {
            string effectivePath = string.IsNullOrWhiteSpace(folderPath) ? defaultFolderName : folderPath;
            if (string.IsNullOrWhiteSpace(effectivePath))
            {
                return root;
            }

            ITcSmTreeItem current = root;
            foreach (string segment in effectivePath.Split('/').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                ITcSmTreeItem next = TryLookupChild(current, segment);
                if (next == null)
                {
                    try
                    {
                        next = current.CreateChild(segment, 601 /* TREEITEMTYPE_PLCFOLDER */, "", null);
                    }
                    catch (Exception ex)
                    {
                        throw new ApiException($"Failed to create folder '{segment}': {ex.Message}", "FOLDER_CREATE_FAILED");
                    }
                }

                current = next;
            }

            return current;
        }

        private async Task<ITcSmTreeItem> ResolveItemAsync(string plcName, string name, string folderPath, string defaultFolderName)
        {
            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem folder = ResolveFolderPath(plcInstance, folderPath, defaultFolderName);
            ITcSmTreeItem item = TryLookupChild(folder, name);
            if (item == null)
            {
                throw new ApiException($"'{name}' not found under {folder.PathName}.", "ITEM_NOT_FOUND");
            }

            return item;
        }

        private static string SafeSubTypeName(ITcSmTreeItem item)
        {
            try
            {
                return item.ItemSubTypeName;
            }
            catch
            {
                return null;
            }
        }

        private static string SafePathName(ITcSmTreeItem item)
        {
            try
            {
                return item.PathName;
            }
            catch
            {
                return null;
            }
        }

        // --- POU ---

        public async Task<CreatePouResponse> CreatePouAsync(string plcName, CreatePouRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            int subType;
            switch (request.Type)
            {
                // Confirmed via reflection over the real TCatSysManagerLib.TREEITEMTYPES enum:
                // TREEITEMTYPE_PLCPOUPROG=602, TREEITEMTYPE_PLCPOUFB=604 - Program/FunctionBlock
                // were swapped in the original (untrusted-source) values.
                case "Program": subType = 602; break;
                case "FunctionBlock": subType = 604; break;
                case "Function": subType = 603; break;
                default: throw new ApiException("type must be 'Program', 'FunctionBlock', or 'Function'.", "INVALID_POU_TYPE");
            }

            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcSmTreeItem pouFolder = ResolveOrCreateFolderPath(plcInstance, request.FolderPath, "POUs");

            string declaration = !string.IsNullOrWhiteSpace(request.Declaration)
                ? request.Declaration
                : BuildDefaultPouDeclaration(request.Type, request.Name, request.ReturnType);

            // Unlike GVLs (vInfo = the full <Declaration><![CDATA[...]]></Declaration> XML, confirmed
            // working), Program/FunctionBlock POUs need vInfo = the IEC language (an IECLANGUAGETYPES
            // value, boxed) - passing the declaration XML there instead throws "Requested value '<the
            // XML>' was not found", .NET's Enum.Parse failure message, confirming CreateChild tried to
            // parse vInfo as an enum. Declaration/Implementation are set afterward via the same
            // ITcPlcDeclaration/ITcPlcImplementation interfaces, exactly like Implementation already
            // was for GVLs' sibling POU case.
            //
            // Function is a THIRD, different case - confirmed empirically: passing
            // IECLANGUAGETYPES.IECLANGUAGE_ST (an Int32-boxed enum) for a Function fails with
            // "the specified vInfo (Type: Int32) is not supported for creating TreeItem type
            // 'TREEITEMTYPE_PLCPOUFUNC'" - a Function needs its return type at creation time (unlike
            // Program/FunctionBlock, which don't return anything), so vInfo is the return type as a
            // plain string (e.g. "INT") instead of the language enum.
            object vInfo = request.Type == "Function"
                ? null
                : (object)IECLANGUAGETYPES.IECLANGUAGE_ST;

            ITcSmTreeItem newItem;
            try
            {
                newItem = pouFolder.CreateChild(request.Name, subType, "", vInfo);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create POU: " + ex.Message, "POU_CREATE_FAILED");
            }

            if (newItem is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = declaration;
            }

            if (!string.IsNullOrWhiteSpace(request.Implementation) && newItem is ITcPlcImplementation impl)
            {
                impl.ImplementationText = request.Implementation;
            }

            bool linkedToTask = false;
            if (request.Type == "Program")
            {
                // A Program POU that's never referenced by a PLC Task compiles clean but is dead
                // code - TwinCAT strips it (and anything only it references) from the actual
                // downloaded boot project. Confirmed empirically via GET /solution/tree: a fresh
                // "Standard PLC Template" auto-wires its default "MAIN" POU under
                // PlcTask^MAIN (itemType 650, TREEITEMTYPE_PLCPROGREF) - a Program POU is only
                // useful if something calls it, so wire it in by default rather than leaving every
                // caller to discover this the hard way.
                linkedToTask = TryLinkPouToTask(plcInstance, request.Name);
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreatePouResponse
            {
                Name = request.Name,
                Type = request.Type,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem),
                LinkedToTask = linkedToTask
            };
        }

        private static bool TryLinkPouToTask(ITcSmTreeItem plcInstance, string pouName)
        {
            // Best-effort: this is a nice-to-have wired on top of an already-successful POU
            // creation, so ANY failure here (including LookupChild throwing - confirmed empirically
            // it throws rather than returning null when the task node's LookupChild target doesn't
            // exist, unlike the folder-level LookupChild calls used elsewhere in this file) must
            // never take down the overall CreatePouAsync response.
            try
            {
                ITcSmTreeItem taskItem = plcInstance.LookupChild("PlcTask");
                if (taskItem == null)
                {
                    return false;
                }

                try
                {
                    if (taskItem.LookupChild(pouName) != null)
                    {
                        return true; // already linked (e.g. re-creating a POU of the same name)
                    }
                }
                catch
                {
                    // LookupChild throwing here means "not found" for this node type - fall through to create.
                }

                taskItem.CreateChild(pouName, 650, "", "");
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string BuildDefaultPouDeclaration(string type, string name, string returnType)
        {
            switch (type)
            {
                case "Program":
                    return $"PROGRAM {name}\nVAR\nEND_VAR";
                case "FunctionBlock":
                    return $"FUNCTION_BLOCK {name}\nVAR_INPUT\nEND_VAR\nVAR_OUTPUT\nEND_VAR\nVAR\nEND_VAR";
                case "Function":
                    return $"FUNCTION {name} : {returnType}\nVAR_INPUT\nEND_VAR\nVAR\nEND_VAR";
                default:
                    return $"PROGRAM {name}\nVAR\nEND_VAR";
            }
        }

        public async Task<PouCodeResponse> GetPouCodeAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "POUs");
            return new PouCodeResponse
            {
                Path = SafePathName(item),
                Declaration = (item as ITcPlcDeclaration)?.DeclarationText,
                Implementation = (item as ITcPlcImplementation)?.ImplementationText
            };
        }

        public async Task<SetPouCodeResponse> SetPouCodeAsync(string plcName, string name, string folderPath, SetPouCodeRequest request)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "POUs");
            var updated = new List<string>();

            if (request.Declaration != null && item is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = request.Declaration;
                updated.Add("Declaration");
            }

            if (request.Implementation != null && item is ITcPlcImplementation impl)
            {
                impl.ImplementationText = request.Implementation;
                updated.Add("Implementation");
            }

            bool? saved = null;
            if (updated.Count > 0)
            {
                saved = await SaveAndVerifyAsync(item, new[] { request.Declaration, request.Implementation });
            }

            return new SetPouCodeResponse { Path = SafePathName(item), Updated = updated, SavedToDisk = saved };
        }

        // --- Methods (TREEITEMTYPE_PLCMETHOD, subtype 609) - children of a FunctionBlock POU.
        // UNVERIFIED until live-tested: whether a returnType-less method accepts null vInfo the
        // same way Program/FunctionBlock POUs do, or needs the empty-string treatment Function
        // needed instead - same class of per-type quirk already seen for DUT/Interface/POU. ---

        public async Task<CreateMethodResponse> CreateMethodAsync(string plcName, string pouName, string folderPath, CreateMethodRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem pouItem = await ResolveItemAsync(plcName, pouName, folderPath, "POUs");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string declaration = !string.IsNullOrWhiteSpace(request.Declaration)
                ? request.Declaration
                : BuildDefaultMethodDeclaration(request.Name, request.ReturnType);

            object vInfo = string.IsNullOrWhiteSpace(request.ReturnType) ? null : (object)request.ReturnType;

            ITcSmTreeItem newItem;
            try
            {
                newItem = pouItem.CreateChild(request.Name, 609 /* TREEITEMTYPE_PLCMETHOD */, "", vInfo);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create method: " + ex.Message, "METHOD_CREATE_FAILED");
            }

            if (newItem is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = declaration;
            }

            if (!string.IsNullOrWhiteSpace(request.Implementation) && newItem is ITcPlcImplementation impl)
            {
                impl.ImplementationText = request.Implementation;
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreateMethodResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        private static string BuildDefaultMethodDeclaration(string name, string returnType)
        {
            return string.IsNullOrWhiteSpace(returnType)
                ? $"METHOD {name}\nVAR_INPUT\nEND_VAR"
                : $"METHOD {name} : {returnType}\nVAR_INPUT\nEND_VAR";
        }

        /// <summary>
        /// Plain-text "single file" view of a POU: Declaration + Implementation, plus (for a
        /// FunctionBlock) each Method's own Declaration + Implementation - the same shape a
        /// developer would see reading the actual source, as opposed to GetProjectRawXmlAsync's
        /// TwinCAT XML/CDATA dump.
        /// </summary>
        public async Task<PouSourceResponse> GetPouSourceAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "POUs");
            return new PouSourceResponse { Path = SafePathName(item), Source = BuildSourceText(item) };
        }

        private static readonly HashSet<string> RecursableSubTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TREEITEMTYPE_PLCMETHOD", "TREEITEMTYPE_PLCPROP",
            "TREEITEMTYPE_PLCPROPGET", "TREEITEMTYPE_PLCPROPSET"
        };

        /// <summary>
        /// Generic subtype -> IEC closing-keyword lookup, used by both BuildSourceText (to append
        /// the right END_XXX on the way out) and the parser (to recognize END_XXX as a section
        /// terminator on the way in) - the same open/close pairing pattern applies uniformly across
        /// every POU-ish construct (Program/FunctionBlock/Function/Method/Property/Get/Set/
        /// Interface), so this is one table rather than special-cased per construct.
        /// </summary>
        private static readonly Dictionary<string, string> ClosingKeywordBySubTypeName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TREEITEMTYPE_PLCPOUPROG"] = "END_PROGRAM",
            ["TREEITEMTYPE_PLCPOUFUNC"] = "END_FUNCTION",
            ["TREEITEMTYPE_PLCPOUFB"] = "END_FUNCTION_BLOCK",
            ["TREEITEMTYPE_PLCMETHOD"] = "END_METHOD",
            ["TREEITEMTYPE_PLCITFMETH"] = "END_METHOD",
            ["TREEITEMTYPE_PLCPROP"] = "END_PROPERTY",
            ["TREEITEMTYPE_PLCITFPROP"] = "END_PROPERTY",
            ["TREEITEMTYPE_PLCPROPGET"] = "END_GET",
            ["TREEITEMTYPE_PLCPROPSET"] = "END_SET",
            ["TREEITEMTYPE_PLCITFPROPGET"] = "END_GET",
            ["TREEITEMTYPE_PLCITFPROPSET"] = "END_SET",
            ["TREEITEMTYPE_PLCITF"] = "END_INTERFACE",
        };

        /// <summary>
        /// Confirmed live: unlike Program/FunctionBlock/Function/Method/Property (whose own
        /// DeclarationText already starts with their own header line, e.g. "METHOD Foo"), a
        /// Property's Get/Set accessors have NO header text of their own at all - DeclarationText is
        /// just the bare VAR block ("PUBLIC\nVAR\nEND_VAR"). Synthesize the GET/SET keyword as a
        /// prefix on the way out so the format reads as proper matched IEC text; strip it back off on
        /// the way in before it reaches DeclarationText (see ParseOneSection's headerIsBareKeyword).
        /// </summary>
        private static readonly Dictionary<string, string> SynthesizedHeaderBySubTypeName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TREEITEMTYPE_PLCPROPGET"] = "GET",
            ["TREEITEMTYPE_PLCPROPSET"] = "SET",
            ["TREEITEMTYPE_PLCITFPROPGET"] = "GET",
            ["TREEITEMTYPE_PLCITFPROPSET"] = "SET",
        };

        private static readonly HashSet<string> ClosingKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "END_PROGRAM", "END_FUNCTION", "END_FUNCTION_BLOCK", "END_METHOD",
            "END_PROPERTY", "END_GET", "END_SET", "END_INTERFACE", "END_CLASS"
        };

        /// <summary>Which header keywords may legally appear nested directly inside another - lets
        /// the parser decide "is this next header line a child of the section I'm parsing, or a
        /// sibling/outer one I should stop and hand back up to my caller".</summary>
        private static readonly Dictionary<string, HashSet<string>> ValidChildHeaders = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROGRAM"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "METHOD", "PROPERTY" },
            ["FUNCTION_BLOCK"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "METHOD", "PROPERTY" },
            ["CLASS"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "METHOD", "PROPERTY" },
            ["INTERFACE"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "METHOD", "PROPERTY" },
            ["PROPERTY"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GET", "SET" },
        };

        private static readonly HashSet<string> NoChildHeaders = new HashSet<string>();

        private static string GetClosingKeyword(string subTypeName)
        {
            return subTypeName != null && ClosingKeywordBySubTypeName.TryGetValue(subTypeName, out string kw) ? kw : null;
        }

        private static string GetSynthesizedHeader(string subTypeName)
        {
            return subTypeName != null && SynthesizedHeaderBySubTypeName.TryGetValue(subTypeName, out string h) ? h : null;
        }

        private static bool IsClosingLine(string line)
        {
            return ClosingKeywords.Contains(line.Trim());
        }

        /// <summary>
        /// Builds this item's own IEC text (with a synthesized GET/SET header if it needs one),
        /// recurses into any declaration/implementation-bearing child (Method, Property, and a
        /// Property's own Get/Set), and closes with the right END_XXX AFTER all of those - so
        /// PROPERTY's END_PROPERTY correctly comes after its nested GET/SET blocks, not before them.
        /// </summary>
        private static string BuildSourceText(ITcSmTreeItem item)
        {
            string subTypeName = SafeSubTypeName(item);
            string declaration = (item as ITcPlcDeclaration)?.DeclarationText ?? "";
            string implementation = (item as ITcPlcImplementation)?.ImplementationText;
            string synthesizedHeader = GetSynthesizedHeader(subTypeName);
            string closingKeyword = GetClosingKeyword(subTypeName);

            var lines = new List<string>();
            if (synthesizedHeader != null)
            {
                // A Get/Set declaration can start with pragmas ({attribute 'TcRpcEnable'}): emit them ABOVE
                // the synthesized GET/SET line, the same place they sit for METHOD/PROPERTY headers, so the
                // parser hands them back to this accessor. Emitting them below the header made them (and
                // the rest of the declaration) parse as implementation - a real round-trip bug, seen live.
                string[] declLines = declaration.Replace("\r\n", "\n").Split('\n');
                int firstNonPragma = 0;
                while (firstNonPragma < declLines.Length && IsPragmaLine(declLines[firstNonPragma]))
                {
                    lines.Add(declLines[firstNonPragma]);
                    firstNonPragma++;
                }

                lines.Add(synthesizedHeader);
                declaration = string.Join("\n", declLines, firstNonPragma, declLines.Length - firstNonPragma);
            }

            lines.Add(declaration);

            if (!string.IsNullOrWhiteSpace(implementation))
            {
                lines.Add("");
                lines.Add(implementation);
            }

            for (int i = 1; i <= item.ChildCount; i++)
            {
                ITcSmTreeItem child = item.Child[i];
                if (RecursableSubTypes.Contains(SafeSubTypeName(child) ?? ""))
                {
                    lines.Add("");
                    lines.Add(BuildSourceText(child));
                }
            }

            if (closingKeyword != null)
            {
                lines.Add(closingKeyword);
            }

            return string.Join("\n", lines);
        }

        /// <summary>
        /// Reverse of GetPouSourceAsync: parses a single plain-text blob back into a tree of sections
        /// mirroring the real nesting (Program/FunctionBlock/Function/Interface/Class -> Method/
        /// Property -> Get/Set), matching each against EXISTING children by name (Get/Set matched
        /// positionally since they have no name of their own - a Property has at most one of each).
        /// Does not create new Methods/Properties/accessors - those must already exist (via the
        /// respective POST endpoints) before their content can be set this way.
        /// </summary>
        public async Task<SetPouSourceResponse> SetPouSourceAsync(string plcName, string name, string folderPath, SetPouSourceRequest request)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "POUs");

            List<ParsedPouSection> topSections = ParsePouSource(request.Source);
            if (topSections.Count == 0)
            {
                throw new ApiException(
                    "No PROGRAM/FUNCTION_BLOCK/FUNCTION/METHOD/PROPERTY/INTERFACE/CLASS header line found in source.",
                    "SOURCE_PARSE_FAILED");
            }

            var updated = new List<string>();
            ParsedPouSection topSection = topSections[0];
            ApplySection(item, topSection, "", updated);
            ApplyChildSections(item, topSection.Children, "", updated);

            var texts = new List<string>();
            CollectSectionTexts(topSection, texts);
            bool? saved = await SaveAndVerifyAsync(item, texts);

            return new SetPouSourceResponse { Path = SafePathName(item), Updated = updated, SavedToDisk = saved };
        }

        private static void CollectSectionTexts(ParsedPouSection section, List<string> texts)
        {
            texts.Add(section.Declaration);
            texts.Add(section.Implementation);
            foreach (ParsedPouSection child in section.Children)
            {
                CollectSectionTexts(child, texts);
            }
        }

        /// <summary>
        /// Saves after a DeclarationText/ImplementationText edit and VERIFIES the result reached the
        /// item's file. Found live: TwinCAT commits an automation-interface edit slightly AFTER the
        /// setter returns, so a Project.Save() straight afterwards writes the state from BEFORE the edit
        /// (each save wrote the previous edit's content; the first edit after creating a property was
        /// never written at all), and File.SaveAll doesn't write PLC objects. So: give the UI thread a
        /// moment, save, read the .TcPOU/.TcGVL/.TcDUT/.TcIO TwinCAT reports for the item (FullPath in
        /// its ProduceXml), and repeat with a growing delay until every text just set is in it.
        /// Returns null if the file path can't be determined (unverified); throws NOT_SAVED_TO_DISK
        /// if the file never shows the edit.
        /// </summary>
        private async Task<bool?> SaveAndVerifyAsync(ITcSmTreeItem item, IEnumerable<string> texts)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            string file = GetItemFilePath(item);
            List<string> expected = texts
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Replace("\r\n", "\n").Trim())
                .ToList();

            for (int attempt = 0; attempt < 8; attempt++)
            {
                await Task.Delay(attempt == 0 ? 100 : 250 * attempt);
                await _sysManagerService.SaveActiveProjectAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                if (file == null)
                {
                    return null;
                }

                if (FileContainsAll(file, expected))
                {
                    return true;
                }
            }

            throw new ApiException(
                $"The edit is in the IDE but was not written to {file} after repeated saves - save the project in the IDE and check the file.",
                "NOT_SAVED_TO_DISK");
        }

        private static string GetItemFilePath(ITcSmTreeItem item)
        {
            try
            {
                XElement xml = XElement.Parse(item.ProduceXml(false));
                XElement fullPath = xml.Descendants("VSProperty")
                    .FirstOrDefault(p => (string)p.Element("Name") == "FullPath");
                string path = (string)fullPath?.Element("Value");
                return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool FileContainsAll(string file, List<string> expected)
        {
            string content;
            try
            {
                content = File.ReadAllText(file).Replace("\r\n", "\n");
            }
            catch (IOException)
            {
                return false; // still being written - retry
            }

            return expected.All(content.Contains);
        }

        private static void ApplyChildSections(ITcSmTreeItem parentItem, List<ParsedPouSection> childSections, string pathPrefix, List<string> updated)
        {
            foreach (ParsedPouSection section in childSections)
            {
                ITcSmTreeItem childItem;
                string label;

                if (string.Equals(section.HeaderKeyword, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    childItem = TryLookupChild(parentItem, "Get");
                    label = pathPrefix + "Get";
                    if (childItem == null)
                    {
                        throw new ApiException(
                            $"Get accessor not found under '{parentItem.PathName}' - create it first via POST .../get.",
                            "ACCESSOR_NOT_FOUND");
                    }
                }
                else if (string.Equals(section.HeaderKeyword, "SET", StringComparison.OrdinalIgnoreCase))
                {
                    childItem = TryLookupChild(parentItem, "Set");
                    label = pathPrefix + "Set";
                    if (childItem == null)
                    {
                        throw new ApiException(
                            $"Set accessor not found under '{parentItem.PathName}' - create it first via POST .../set.",
                            "ACCESSOR_NOT_FOUND");
                    }
                }
                else
                {
                    childItem = TryLookupChild(parentItem, section.Name);
                    label = pathPrefix + section.HeaderKeyword + ":" + section.Name;
                    if (childItem == null)
                    {
                        throw new ApiException(
                            $"{section.HeaderKeyword} '{section.Name}' not found under '{parentItem.PathName}' - create it first.",
                            "SECTION_NOT_FOUND");
                    }
                }

                ApplySection(childItem, section, label, updated);
                ApplyChildSections(childItem, section.Children, label + ":", updated);
            }
        }

        private static void ApplySection(ITcSmTreeItem item, ParsedPouSection section, string label, List<string> updated)
        {
            if (item is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = section.Declaration;
                updated.Add(string.IsNullOrEmpty(label) ? "Declaration" : label + ":Declaration");
            }

            if (item is ITcPlcImplementation impl)
            {
                impl.ImplementationText = section.Implementation;
                updated.Add(string.IsNullOrEmpty(label) ? "Implementation" : label + ":Implementation");
            }
        }

        private sealed class ParsedPouSection
        {
            public string HeaderKeyword;
            public string Name;
            public string Declaration;
            public string Implementation;
            public List<ParsedPouSection> Children = new List<ParsedPouSection>();
        }

        private static readonly HashSet<string> VarSectionKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "VAR", "VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT", "VAR_TEMP", "VAR_STAT",
            "VAR_GLOBAL", "VAR_EXTERNAL", "VAR_INST", "VAR_ACCESS", "VAR_CONFIG"
        };

        private static bool IsHeaderLine(string line)
        {
            string trimmed = line.Trim();
            if (string.Equals(trimmed, "GET", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "SET", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return trimmed.StartsWith("PROGRAM ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("FUNCTION_BLOCK ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("FUNCTION ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("METHOD ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("PROPERTY ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("INTERFACE ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("CLASS ", StringComparison.OrdinalIgnoreCase);
        }

        private static string ExtractHeaderKeyword(string line)
        {
            string trimmed = line.Trim();
            if (string.Equals(trimmed, "GET", StringComparison.OrdinalIgnoreCase)) return "GET";
            if (string.Equals(trimmed, "SET", StringComparison.OrdinalIgnoreCase)) return "SET";

            string[] tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            return tokens.Length > 0 ? tokens[0].ToUpperInvariant() : null;
        }

        /// <summary>Confirmed live: TwinCAT's own generated Property declaration includes an access
        /// modifier between the keyword and the name ("PROPERTY PUBLIC MyProp : BOOL") - Method may
        /// do the same. Skip any of these rather than assuming the name is always token[1].</summary>
        private static readonly HashSet<string> AccessModifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PUBLIC", "PRIVATE", "PROTECTED", "INTERNAL"
        };

        private static string ExtractHeaderName(string line)
        {
            string trimmed = line.Trim();
            if (string.Equals(trimmed, "GET", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "SET", StringComparison.OrdinalIgnoreCase))
            {
                return null; // no name token - Get/Set are matched positionally, not by name
            }

            string[] tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int idx = 1; idx < tokens.Length; idx++)
            {
                if (!AccessModifiers.Contains(tokens[idx]))
                {
                    return tokens[idx];
                }
            }

            return null;
        }

        private static bool IsVarSectionStart(string line)
        {
            string trimmed = line.Trim();
            int spaceIdx = trimmed.IndexOfAny(new[] { ' ', '\t' });
            string keyword = spaceIdx >= 0 ? trimmed.Substring(0, spaceIdx) : trimmed;
            return VarSectionKeywords.Contains(keyword);
        }

        private static bool IsEndVarLine(string line)
        {
            return line.Trim().StartsWith("END_VAR", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A line consisting solely of a pragma, e.g. "{attribute 'monitoring' := 'call'}".</summary>
        private static bool IsPragmaLine(string line)
        {
            string trimmed = line.Trim();
            return trimmed.Length > 1 && trimmed[0] == '{' && trimmed[trimmed.Length - 1] == '}';
        }

        /// <summary>
        /// If lines[i] starts a run of pragma lines directly followed by a header line, returns the
        /// index of that header; otherwise -1. TwinCAT stores a construct's attributes as the first
        /// lines of its own DeclarationText, ABOVE the header ("{attribute 'monitoring' := 'call'}\n
        /// PROPERTY PUBLIC Foo : INT"), so such a run belongs to the following section - without this
        /// it was swallowed into the enclosing section's implementation (or dropped at top level).
        /// Pragmas not directly above a header (e.g. {warning ...}/{region ...} in a body) stay as content.
        /// </summary>
        private static int HeaderAfterPragmas(string[] lines, int i)
        {
            int j = i;
            while (j < lines.Length && IsPragmaLine(lines[j]))
            {
                j++;
            }

            return j > i && j < lines.Length && IsHeaderLine(lines[j]) ? j : -1;
        }

        private static List<ParsedPouSection> ParsePouSource(string source)
        {
            var sections = new List<ParsedPouSection>();
            if (string.IsNullOrWhiteSpace(source))
            {
                return sections;
            }

            string[] lines = source.Replace("\r\n", "\n").Split('\n');
            int i = 0;
            while (i < lines.Length)
            {
                while (i < lines.Length && !IsHeaderLine(lines[i]) && HeaderAfterPragmas(lines, i) < 0)
                {
                    i++;
                }

                if (i >= lines.Length)
                {
                    break;
                }

                sections.Add(ParseOneSection(lines, ref i));
            }

            return sections;
        }

        /// <summary>
        /// Parses one section (leading pragmas, header, declaration's VAR blocks, implementation, and
        /// any nested child sections) starting at lines[i], advancing i past everything it consumed -
        /// including its own closing END_XXX line, if one was found - so the caller resumes exactly
        /// where this section ended. lines[i] is either the header itself or the first of a run of
        /// pragma lines directly above it (see HeaderAfterPragmas); those pragmas become the first
        /// lines of the section's declaration, which is where TwinCAT keeps them.
        /// </summary>
        private static ParsedPouSection ParseOneSection(string[] lines, ref int i)
        {
            var leadingPragmas = new List<string>();
            int headerIndex = HeaderAfterPragmas(lines, i);
            if (headerIndex >= 0)
            {
                for (; i < headerIndex; i++)
                {
                    leadingPragmas.Add(lines[i]);
                }
            }

            string headerLine = lines[i];
            string headerKeyword = ExtractHeaderKeyword(headerLine);
            string name = ExtractHeaderName(headerLine);
            bool headerIsBareKeyword = string.Equals(headerKeyword, "GET", StringComparison.OrdinalIgnoreCase)
                || string.Equals(headerKeyword, "SET", StringComparison.OrdinalIgnoreCase);
            i++;

            var declLines = new List<string>(leadingPragmas);
            if (!headerIsBareKeyword)
            {
                declLines.Add(headerLine);
            }

            // A standalone access-modifier line can precede the VAR block - confirmed live for
            // Get/Set, which (unlike Method/Property) have no header text of their own to carry it,
            // so it appears as its own line instead. Without this, it fell through to being treated
            // as implementation content instead of declaration - a real bug, not just cosmetic: it
            // meant DeclarationText ended up empty and the VAR block landed in ImplementationText,
            // which TwinCAT would reject at build time even though CreateChild/property-set here
            // don't validate immediately.
            // Pragmas right after a bare GET/SET line are also declaration (source written by an older
            // version of this endpoint put an accessor's pragmas there).
            while (headerIsBareKeyword && i < lines.Length && IsPragmaLine(lines[i]))
            {
                declLines.Add(lines[i]);
                i++;
            }

            if (i < lines.Length && AccessModifiers.Contains(lines[i].Trim()))
            {
                declLines.Add(lines[i]);
                i++;
            }

            while (i < lines.Length && IsVarSectionStart(lines[i]))
            {
                declLines.Add(lines[i]);
                i++;
                while (i < lines.Length && !IsEndVarLine(lines[i]))
                {
                    declLines.Add(lines[i]);
                    i++;
                }

                if (i < lines.Length)
                {
                    declLines.Add(lines[i]); // the END_VAR line itself
                    i++;
                }
            }

            HashSet<string> validChildren = ValidChildHeaders.TryGetValue(headerKeyword ?? "", out HashSet<string> vc) ? vc : NoChildHeaders;
            var implLines = new List<string>();
            var children = new List<ParsedPouSection>();

            while (i < lines.Length && !IsClosingLine(lines[i]))
            {
                int pragmaHeader = HeaderAfterPragmas(lines, i);
                if (IsHeaderLine(lines[i]) || pragmaHeader >= 0)
                {
                    // For a pragma run, judge by the header below it; if that header isn't a child of
                    // this construct, leave i at the first pragma so the caller gets the run with it.
                    string childKeyword = ExtractHeaderKeyword(lines[pragmaHeader >= 0 ? pragmaHeader : i]);
                    if (validChildren.Contains(childKeyword ?? ""))
                    {
                        children.Add(ParseOneSection(lines, ref i));
                        continue;
                    }

                    // Not a valid child of this construct - stop here; the caller is expecting
                    // either its own closing line or a sibling/outer header at this position.
                    break;
                }

                implLines.Add(lines[i]);
                i++;
            }

            if (i < lines.Length && IsClosingLine(lines[i]))
            {
                i++; // consume the END_XXX terminator itself - not part of the implementation text
            }

            return new ParsedPouSection
            {
                HeaderKeyword = headerKeyword,
                Name = name,
                Declaration = string.Join("\n", declLines).TrimEnd(),
                Implementation = string.Join("\n", implLines).Trim(),
                Children = children
            };
        }

        // --- Properties (subtype 611, TREEITEMTYPE_PLCPROP) - children of a FunctionBlock POU.
        // UNVERIFIED until live-tested: correct vInfo, and whether CreateChild auto-creates Get/Set
        // accessor children or whether those need their own separate creation call - the Children
        // list on the response is a deliberate diagnostic for this while it's being worked out. ---

        public async Task<CreatePropertyResponse> CreatePropertyAsync(string plcName, string pouName, string folderPath, CreatePropertyRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem pouItem = await ResolveItemAsync(plcName, pouName, folderPath, "POUs");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            object vInfo = string.IsNullOrWhiteSpace(request.Type) ? null : (object)request.Type;

            ITcSmTreeItem newItem;
            try
            {
                newItem = pouItem.CreateChild(request.Name, 611 /* TREEITEMTYPE_PLCPROP */, "", vInfo);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create property: " + ex.Message, "PROPERTY_CREATE_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            var children = new List<string>();
            for (int i = 1; i <= newItem.ChildCount; i++)
            {
                ITcSmTreeItem child = newItem.Child[i];
                children.Add($"{child.Name} ({SafeSubTypeName(child)})");
            }

            return new CreatePropertyResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem),
                Children = children
            };
        }

        /// <summary>
        /// Creates the Get or Set accessor under an existing Property - confirmed live these do NOT
        /// auto-create when the Property itself is created. "Get"/"Set" are used as the literal
        /// child names, matching what the TwinCAT IDE itself calls them.
        /// </summary>
        public async Task<CreatePropertyAccessorResponse> CreatePropertyAccessorAsync(string plcName, string pouName, string propertyName, string folderPath, string kind)
        {
            ITcSmTreeItem pouItem = await ResolveItemAsync(plcName, pouName, folderPath, "POUs");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem propertyItem = TryLookupChild(pouItem, propertyName);
            if (propertyItem == null)
            {
                throw new ApiException($"Property '{propertyName}' not found under '{pouItem.PathName}'.", "PROPERTY_NOT_FOUND");
            }

            int subType = string.Equals(kind, "Get", StringComparison.OrdinalIgnoreCase)
                ? 613 /* TREEITEMTYPE_PLCPROPGET */
                : 614 /* TREEITEMTYPE_PLCPROPSET */;

            ITcSmTreeItem newItem;
            try
            {
                newItem = propertyItem.CreateChild(kind, subType, "", null);
            }
            catch (Exception ex)
            {
                throw new ApiException($"Failed to create {kind} accessor: " + ex.Message, "ACCESSOR_CREATE_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreatePropertyAccessorResponse
            {
                Name = kind,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        // --- GVL ---

        public async Task<CreateGvlResponse> CreateGvlAsync(string plcName, CreateGvlRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            if (string.IsNullOrWhiteSpace(request.Declaration))
            {
                throw new ApiException("Body field 'declaration' is required.", "DECLARATION_REQUIRED");
            }

            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcSmTreeItem gvlFolder = ResolveOrCreateFolderPath(plcInstance, request.FolderPath, "GVLs");

            // Same bug/fix as POUs: passing the <Declaration><![CDATA[...]]></Declaration>-wrapped
            // XML as vInfo does NOT get unwrapped by CreateChild for GVLs either - it gets stored
            // VERBATIM (confirmed empirically via GET /plc/gvls/{name} echoing the literal XML back),
            // which then fails to parse as ST. This went unnoticed for a while because the only thing
            // referencing the GVL was dead code (an unwired POU) that never got semantically checked.
            // Fix: vInfo = language marker, set the real declaration via ITcPlcDeclaration afterward.
            ITcSmTreeItem newItem;
            try
            {
                newItem = gvlFolder.CreateChild(request.Name, 615, "", IECLANGUAGETYPES.IECLANGUAGE_ST);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create GVL: " + ex.Message, "GVL_CREATE_FAILED");
            }

            if (newItem is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = request.Declaration;
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreateGvlResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        public async Task<GvlCodeResponse> GetGvlCodeAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "GVLs");
            return new GvlCodeResponse
            {
                Path = SafePathName(item),
                Declaration = (item as ITcPlcDeclaration)?.DeclarationText
            };
        }

        public async Task<SetGvlCodeResponse> SetGvlCodeAsync(string plcName, string name, string folderPath, SetGvlCodeRequest request)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "GVLs");
            bool updated = false;

            if (request.Declaration != null && item is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = request.Declaration;
                updated = true;
            }

            bool? saved = null;
            if (updated)
            {
                saved = await SaveAndVerifyAsync(item, new[] { request.Declaration });
            }

            return new SetGvlCodeResponse { Path = SafePathName(item), Updated = updated, SavedToDisk = saved };
        }

        // --- DUT ---

        public async Task<CreateDutResponse> CreateDutAsync(string plcName, CreateDutRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            if (string.IsNullOrWhiteSpace(request.Declaration))
            {
                throw new ApiException("Body field 'declaration' is required.", "DECLARATION_REQUIRED");
            }

            int subType;
            switch (request.DutType)
            {
                // Confirmed via reflection over the real TCatSysManagerLib.TREEITEMTYPES enum: the
                // original values here (610/611/612/613) actually mean PLCITFMETH/PLCPROP/
                // PLCITFPROP/PLCPROPGET - nothing to do with DUTs. Real DUT values:
                // TREEITEMTYPE_PLCDUTSTRUCT=606, _PLCDUTENUM=605, _PLCDUTALIAS=623, _PLCDUTUNION=607.
                case "Struct": subType = 606; break;
                case "Enum": subType = 605; break;
                case "Alias":
                    subType = 623;
                    if (string.IsNullOrWhiteSpace(request.BaseType))
                    {
                        throw new ApiException("Body field 'baseType' is required when dutType is 'Alias'.", "BASE_TYPE_REQUIRED");
                    }
                    break;
                case "Union": subType = 607; break;
                default: throw new ApiException("dutType must be 'Struct', 'Enum', 'Alias', or 'Union'.", "INVALID_DUT_TYPE");
            }

            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcSmTreeItem dutFolder = ResolveOrCreateFolderPath(plcInstance, request.FolderPath, "DUTs");

            // Confirmed live testing: unlike GVLs, DUTs reject IECLANGUAGETYPES.IECLANGUAGE_ST as
            // vInfo ("the specified vInfo (Type: Int32) is not supported for creating TreeItem type
            // 'TREEITEMTYPE_PLCDUTSTRUCT'" etc) - same class of per-type vInfo quirk already
            // documented for POU Function above. null works for Struct/Enum/Union; Alias is a THIRD
            // case (confirmed live: null throws "Base class not specified!") needing its base type
            // name as a plain string vInfo, mirroring Function's return-type-as-string requirement.
            object vInfo = request.DutType == "Alias" ? request.BaseType : null;

            ITcSmTreeItem newItem;
            try
            {
                newItem = dutFolder.CreateChild(request.Name, subType, "", vInfo);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create DUT: " + ex.Message, "DUT_CREATE_FAILED");
            }

            if (newItem is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = request.Declaration;
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreateDutResponse
            {
                Name = request.Name,
                DutType = request.DutType,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        public async Task<DutCodeResponse> GetDutCodeAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "DUTs");
            return new DutCodeResponse
            {
                Path = SafePathName(item),
                Declaration = (item as ITcPlcDeclaration)?.DeclarationText
            };
        }

        public async Task<SetDutCodeResponse> SetDutCodeAsync(string plcName, string name, string folderPath, SetDutCodeRequest request)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, "DUTs");
            bool updated = false;

            if (request.Declaration != null && item is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = request.Declaration;
                updated = true;
            }

            bool? saved = null;
            if (updated)
            {
                saved = await SaveAndVerifyAsync(item, new[] { request.Declaration });
            }

            return new SetDutCodeResponse { Path = SafePathName(item), Updated = updated, SavedToDisk = saved };
        }

        // --- Folders ---

        public async Task<CreateFolderResponse> CreateFolderAsync(string plcName, CreateFolderRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // FolderPath here is the PARENT location (auto-created if missing) - Name is the new
            // folder being created inside it, not an existing path segment to walk.
            ITcSmTreeItem parent = ResolveOrCreateFolderPath(plcInstance, request.FolderPath, null);

            ITcSmTreeItem newItem;
            try
            {
                newItem = parent.CreateChild(request.Name, 601 /* TREEITEMTYPE_PLCFOLDER */, "", null);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create folder: " + ex.Message, "FOLDER_CREATE_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreateFolderResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        // --- Interfaces (container-level only, mirrors DUTs/GVLs) ---

        public async Task<CreateInterfaceResponse> CreateInterfaceAsync(string plcName, CreateInterfaceRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            if (string.IsNullOrWhiteSpace(request.Declaration))
            {
                throw new ApiException("Body field 'declaration' is required.", "DECLARATION_REQUIRED");
            }

            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // No Beckhoff-standard "Interfaces" folder convention exists (the Standard PLC Template
            // only creates DUTs/GVLs/POUs plus a root-level task) - default to the project root.
            ITcSmTreeItem itfFolder = ResolveOrCreateFolderPath(plcInstance, request.FolderPath, null);

            // Confirmed live testing: like DUTs (Struct/Enum/Union), interfaces reject
            // IECLANGUAGETYPES.IECLANGUAGE_ST as vInfo ("the specified vInfo (Type: Int32) is not
            // supported for creating TreeItem type 'TREEITEMTYPE_PLCITF'") - null works instead;
            // declaration set afterward via ITcPlcDeclaration exactly as DUT/GVL.
            ITcSmTreeItem newItem;
            try
            {
                newItem = itfFolder.CreateChild(request.Name, 618 /* TREEITEMTYPE_PLCITF */, "", null);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create interface: " + ex.Message, "INTERFACE_CREATE_FAILED");
            }

            if (newItem is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = request.Declaration;
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreateInterfaceResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        public async Task<InterfaceCodeResponse> GetInterfaceCodeAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, null);
            return new InterfaceCodeResponse
            {
                Path = SafePathName(item),
                Declaration = (item as ITcPlcDeclaration)?.DeclarationText
            };
        }

        public async Task<SetInterfaceCodeResponse> SetInterfaceCodeAsync(string plcName, string name, string folderPath, SetInterfaceCodeRequest request)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, null);
            bool updated = false;

            if (request.Declaration != null && item is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = request.Declaration;
                updated = true;
            }

            bool? saved = null;
            if (updated)
            {
                saved = await SaveAndVerifyAsync(item, new[] { request.Declaration });
            }

            return new SetInterfaceCodeResponse { Path = SafePathName(item), Updated = updated, SavedToDisk = saved };
        }

        // --- Interface Methods/Properties (TREEITEMTYPE_PLCITFMETH=610/PLCITFPROP=612/
        // PLCITFPROPGET=654/PLCITFPROPSET=655) - children of an Interface container, mirroring the
        // POU-scoped CreateMethodAsync/CreatePropertyAsync/CreatePropertyAccessorAsync above exactly,
        // except resolution defaults to the project root (matching CreateInterfaceAsync) rather than
        // "POUs". Unlike every other subtype in this file, these four ARE confirmed live via
        // reflection over the real TCatSysManagerLib.TREEITEMTYPES enum (which does exist and is
        // complete for this family, contrary to the "no backing enum anywhere" assumption elsewhere
        // in this file - that assumption held for POU/GVL/DUT/PLC-project subtypes specifically, not
        // universally) - NOT guesses reused from the POU-context values (609/611/613/614), which
        // fail with "Cannot insert 'X' below 'Y'" when tried against an Interface container. ---

        public async Task<CreateMethodResponse> CreateInterfaceMethodAsync(string plcName, string interfaceName, string folderPath, CreateMethodRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem itfItem = await ResolveItemAsync(plcName, interfaceName, folderPath, null);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string declaration = !string.IsNullOrWhiteSpace(request.Declaration)
                ? request.Declaration
                : BuildDefaultMethodDeclaration(request.Name, request.ReturnType);

            object vInfo = string.IsNullOrWhiteSpace(request.ReturnType) ? null : (object)request.ReturnType;

            ITcSmTreeItem newItem;
            try
            {
                newItem = itfItem.CreateChild(request.Name, 610 /* TREEITEMTYPE_PLCITFMETH */, "", vInfo);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create interface method: " + ex.Message, "INTERFACE_METHOD_CREATE_FAILED");
            }

            if (newItem is ITcPlcDeclaration decl)
            {
                decl.DeclarationText = declaration;
            }

            if (!string.IsNullOrWhiteSpace(request.Implementation) && newItem is ITcPlcImplementation impl)
            {
                impl.ImplementationText = request.Implementation;
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreateMethodResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        public async Task<CreatePropertyResponse> CreateInterfacePropertyAsync(string plcName, string interfaceName, string folderPath, CreatePropertyRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem itfItem = await ResolveItemAsync(plcName, interfaceName, folderPath, null);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            object vInfo = string.IsNullOrWhiteSpace(request.Type) ? null : (object)request.Type;

            ITcSmTreeItem newItem;
            try
            {
                newItem = itfItem.CreateChild(request.Name, 612 /* TREEITEMTYPE_PLCITFPROP */, "", vInfo);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create interface property: " + ex.Message, "INTERFACE_PROPERTY_CREATE_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            var children = new List<string>();
            for (int i = 1; i <= newItem.ChildCount; i++)
            {
                ITcSmTreeItem child = newItem.Child[i];
                children.Add($"{child.Name} ({SafeSubTypeName(child)})");
            }

            return new CreatePropertyResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem),
                Children = children
            };
        }

        public async Task<CreatePropertyAccessorResponse> CreateInterfacePropertyAccessorAsync(string plcName, string interfaceName, string propertyName, string folderPath, string kind)
        {
            ITcSmTreeItem itfItem = await ResolveItemAsync(plcName, interfaceName, folderPath, null);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem propertyItem = TryLookupChild(itfItem, propertyName);
            if (propertyItem == null)
            {
                throw new ApiException($"Property '{propertyName}' not found under '{itfItem.PathName}'.", "PROPERTY_NOT_FOUND");
            }

            int subType = string.Equals(kind, "Get", StringComparison.OrdinalIgnoreCase)
                ? 654 /* TREEITEMTYPE_PLCITFPROPGET */
                : 655 /* TREEITEMTYPE_PLCITFPROPSET */;

            ITcSmTreeItem newItem;
            try
            {
                newItem = propertyItem.CreateChild(kind, subType, "", null);
            }
            catch (Exception ex)
            {
                throw new ApiException($"Failed to create {kind} accessor: " + ex.Message, "ACCESSOR_CREATE_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreatePropertyAccessorResponse
            {
                Name = kind,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem)
            };
        }

        // --- Generic rename/move/delete for any named child under a PLC project (folders, POUs,
        // tasks, etc) - see PlcCodeDtos.cs for why this exists alongside /solution/tree/rename|move:
        // those resolve via ITcSysManager3.LookupTreeItem(fullPathString), which TwinCAT itself
        // refuses for hidden subitems ("Hidden subitem 'X Project' ... not found. Please correct the
        // search path string!" - confirmed live) - the "<name> Project" node every POU/GVL/task lives
        // under is exactly such a hidden subitem. ResolveItemAsync's LookupChild-based walk (used by
        // every other endpoint in this file) does not have that limitation. ---

        public async Task<RenameTreeItemResponse> RenamePlcItemAsync(string plcName, string name, string folderPath, RenameTreeItemRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, null);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string oldName = item.Name;
            try
            {
                item.Name = request.Name;
            }
            catch (Exception ex)
            {
                throw new ApiException("Rename failed: " + ex.Message, "RENAME_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new RenameTreeItemResponse
            {
                PathName = SafePathName(item),
                OldName = oldName,
                NewName = request.Name
            };
        }

        public async Task<MoveTreeItemResponse> MovePlcItemAsync(string plcName, string name, string folderPath, MoveTreeItemRequest request)
        {
            // Unlike the generic /solution/tree/move (which requires an explicit destination path
            // string), an empty/omitted destPath here means "move to the PLC project root" - matching
            // every other folderPath convention in this file (null/empty = root).
            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem sourceParent = ResolveFolderPath(plcInstance, folderPath, null);
            ITcSmTreeItem source = TryLookupChild(sourceParent, name);
            if (source == null)
            {
                throw new ApiException($"'{name}' not found under {sourceParent.PathName}.", "ITEM_NOT_FOUND");
            }

            ITcSmTreeItem destParent = ResolveOrCreateFolderPath(plcInstance, request.DestPath, null);

            // Same ExportChild/ImportChild/DeleteChild dance as the generic /solution/tree/move -
            // ExportChild needs a zip-container filename, not a plain ".xti" one.
            string tempFile = Path.Combine(Path.GetTempPath(), $"{name}_{Guid.NewGuid():N}.zip");

            try
            {
                sourceParent.ExportChild(name, tempFile);

                ITcSmTreeItem newItem = destParent.ImportChild(tempFile, "", true, "");
                if (newItem == null)
                {
                    throw new ApiException($"Import into '{request.DestPath}' returned no item.", "MOVE_FAILED");
                }

                sourceParent.DeleteChild(name);

                await _sysManagerService.SaveActiveProjectAsync();

                return new MoveTreeItemResponse
                {
                    OldPathName = SafePathName(source),
                    NewPathName = SafePathName(newItem)
                };
            }
            finally
            {
                try { File.Delete(tempFile); } catch { /* best-effort cleanup */ }
            }
        }

        /// <summary>Raw ProduceXml(false) dump for any named child under a PLC project - same
        /// diagnostic role as TcSysManagerService.GetTreeXmlAsync, but reachable for items under the
        /// hidden "&lt;name&gt; Project" node (Tasks, POUs, etc) that the generic path-string-based
        /// version can't resolve.</summary>
        public async Task<string> GetPlcItemXmlAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, null);
            return item.ProduceXml(false);
        }

        public async Task<DeletePlcItemResponse> DeletePlcItemAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem parent = ResolveFolderPath(plcInstance, folderPath, null);
            ITcSmTreeItem item = TryLookupChild(parent, name);
            if (item == null)
            {
                throw new ApiException($"'{name}' not found under {parent.PathName}.", "ITEM_NOT_FOUND");
            }

            try
            {
                parent.DeleteChild(name);
            }
            catch (Exception ex)
            {
                throw new ApiException("Delete failed: " + ex.Message, "DELETE_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new DeletePlcItemResponse { Name = name, Deleted = true };
        }

        // --- Tasks (TREEITEMTYPE_PLCTASK=621, confirmed via TCatSysManagerLib.TREEITEMTYPES enum
        // reflection, not guessed) - a PLC-side "referenced task" pointer, NOT the real task itself
        // (see TcSysManagerService.CreateRealTimeTaskAsync for that, and PlcCodeDtos.cs for the full
        // two-kinds-of-task story). Its own Priority/CycleTime are cosmetic - what actually matters is
        // the LinkedTask assignment set by AssignTaskAsync below. Created bare here; always follow up
        // with AssignTaskAsync or it will download/login without error but never cycle. ---

        public async Task<CreateTaskResponse> CreateTaskAsync(string plcName, CreateTaskRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            if (string.IsNullOrWhiteSpace(request.RealTimeTaskName))
            {
                throw new ApiException("Body field 'realTimeTaskName' is required.", "REALTIMETASKNAME_REQUIRED");
            }

            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem folder = ResolveOrCreateFolderPath(plcInstance, request.FolderPath, null);

            // CreateChild requires the new item's OWN name to already match a real-time task under
            // TIRT - create with that matching name first (auto-populates LinkedTask), then rename to
            // the caller's requested name if different (confirmed live: rename preserves LinkedTask).
            ITcSmTreeItem newItem;
            try
            {
                newItem = folder.CreateChild(request.RealTimeTaskName, 621 /* TREEITEMTYPE_PLCTASK */, "", null);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create task: " + ex.Message, "TASK_CREATE_FAILED");
            }

            if (!string.Equals(newItem.Name, request.Name, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    newItem.Name = request.Name;
                }
                catch (Exception ex)
                {
                    throw new ApiException("Task created but rename to requested name failed: " + ex.Message, "TASK_RENAME_FAILED");
                }
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new CreateTaskResponse
            {
                Name = request.Name,
                Path = SafePathName(newItem),
                SubTypeName = SafeSubTypeName(newItem),
                LinkedTask = (newItem as ITcPlcTaskReference)?.LinkedTask
            };
        }

        public async Task<TaskListResponse> ListTasksAsync(string plcName, string folderPath)
        {
            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem folder = ResolveFolderPath(plcInstance, folderPath, null);
            var names = new List<string>();
            for (int i = 1; i <= folder.ChildCount; i++)
            {
                ITcSmTreeItem child = folder.Child[i];
                if (string.Equals(SafeSubTypeName(child), "TREEITEMTYPE_PLCTASK", StringComparison.OrdinalIgnoreCase))
                {
                    names.Add(child.Name);
                }
            }

            return new TaskListResponse { Names = names };
        }

        public async Task<TaskResponse> GetTaskAsync(string plcName, string name, string folderPath)
        {
            ITcSmTreeItem item = await ResolveTaskAsync(plcName, name, folderPath);
            return new TaskResponse
            {
                Name = name,
                Path = SafePathName(item),
                LinkedTask = (item as ITcPlcTaskReference)?.LinkedTask
            };
        }

        public async Task<DeletePlcItemResponse> DeleteTaskAsync(string plcName, string name, string folderPath)
        {
            return await DeletePlcItemAsync(plcName, name, folderPath);
        }

        /// <summary>
        /// "Assign to Task" - links this referenced task to a real-time task under TIRT by name
        /// (server prefixes "TIRT^"). Uses the real typed COM property, ITcPlcTaskReference.LinkedTask
        /// (string get/set) - found via reflection after the user pushed back on an earlier
        /// ProduceXml/ConsumeXml-based draft ("are you creating the task by XML? you can't create it
        /// with an actual function call?"); a dedicated interface for exactly this did exist, just
        /// missed on the first reflection pass over _ITcTaskDef.
        /// </summary>
        public async Task<AssignTaskResponse> AssignTaskAsync(string plcName, string name, string folderPath, AssignTaskRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.RealTimeTaskName))
            {
                throw new ApiException("Body field 'realTimeTaskName' is required.", "REALTIMETASKNAME_REQUIRED");
            }

            ITcSmTreeItem item = await ResolveItemAsync(plcName, name, folderPath, null);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string linkedTask = "TIRT^" + request.RealTimeTaskName;

            if (!(item is ITcPlcTaskReference taskRef))
            {
                throw new ApiException($"'{name}' is not a PLC task reference.", "NOT_A_TASK_REFERENCE");
            }

            try
            {
                taskRef.LinkedTask = linkedTask;
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to assign task: " + ex.Message, "TASK_ASSIGN_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new AssignTaskResponse { TaskName = name, LinkedTask = linkedTask };
        }

        // --- Task program linking (links/unlinks an EXISTING Program POU into an EXISTING Task's
        // call list - does NOT create Task entities themselves; see TryLinkPouToTask above for the
        // best-effort auto-link done at POU-creation time, which this generalizes for explicit use
        // against any task, including ones moved out of the project root into a subfolder). ---

        private async Task<ITcSmTreeItem> ResolveTaskAsync(string plcName, string taskName, string folderPath)
        {
            ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Beckhoff's Standard PLC Template places its default task directly at the project root,
            // not inside a folder - null default here matches that, but folderPath must be
            // overridable since a task can be (and, live-tested this session, was) moved into a
            // user-created subfolder.
            ITcSmTreeItem folder = ResolveFolderPath(plcInstance, folderPath, null);
            ITcSmTreeItem task = TryLookupChild(folder, taskName);
            if (task == null)
            {
                throw new ApiException($"Task '{taskName}' not found under {folder.PathName}.", "TASK_NOT_FOUND");
            }

            return task;
        }

        public async Task<LinkProgramToTaskResponse> LinkProgramToTaskAsync(string plcName, string taskName, string folderPath, LinkProgramToTaskRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.ProgramName))
            {
                throw new ApiException("Body field 'programName' is required.", "PROGRAM_NAME_REQUIRED");
            }

            ITcSmTreeItem task = await ResolveTaskAsync(plcName, taskName, folderPath);

            bool alreadyLinked = false;
            ITcSmTreeItem refItem = TryLookupChild(task, request.ProgramName);
            if (refItem == null)
            {
                try
                {
                    refItem = task.CreateChild(request.ProgramName, 650 /* TREEITEMTYPE_PLCPROGREF */, "", "");
                }
                catch (Exception ex)
                {
                    throw new ApiException("Failed to link program to task: " + ex.Message, "TASK_LINK_FAILED");
                }
            }
            else
            {
                alreadyLinked = true;
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new LinkProgramToTaskResponse
            {
                TaskName = taskName,
                ProgramName = request.ProgramName,
                Path = SafePathName(refItem),
                AlreadyLinked = alreadyLinked
            };
        }

        public async Task<UnlinkProgramFromTaskResponse> UnlinkProgramFromTaskAsync(string plcName, string taskName, string folderPath, string programName)
        {
            ITcSmTreeItem task = await ResolveTaskAsync(plcName, taskName, folderPath);

            bool removed = false;
            if (TryLookupChild(task, programName) != null)
            {
                try
                {
                    task.DeleteChild(programName);
                    removed = true;
                }
                catch (Exception ex)
                {
                    throw new ApiException("Failed to unlink program from task: " + ex.Message, "TASK_UNLINK_FAILED");
                }
            }

            if (removed)
            {
                await _sysManagerService.SaveActiveProjectAsync();
            }

            return new UnlinkProgramFromTaskResponse { TaskName = taskName, ProgramName = programName, Removed = removed };
        }

        public async Task<TaskProgramListResponse> ListTaskProgramsAsync(string plcName, string taskName, string folderPath)
        {
            ITcSmTreeItem task = await ResolveTaskAsync(plcName, taskName, folderPath);

            var programs = new List<string>();
            for (int i = 1; i <= task.ChildCount; i++)
            {
                ITcSmTreeItem child = task.Child[i];
                // Confirmed live: ItemSubType (the Int32 property) failed to identify PLCPROGREF
                // children here (silently filtered everything out via the catch-and-return--1
                // fallback) even though the child genuinely was one (confirmed via GET /solution/tree
                // showing itemType 650 for it) - ItemSubTypeName (string), already proven working
                // throughout this file via SafeSubTypeName, does not have this problem.
                if (SafeSubTypeName(child) == "TREEITEMTYPE_PLCPROGREF")
                {
                    programs.Add(child.Name);
                }
            }

            return new TaskProgramListResponse { TaskName = taskName, Programs = programs };
        }

        // --- Project metadata (Company/Title/Version/Author/DefaultNamespace/Released/Placeholder/
        // ReferencedLibrary - the "Project Information" properties set via the PLC project's
        // Properties dialog) ---
        //
        // CONFIRMED via live GET /solution/projects/plc/{name}/xml against a real project
        // (SomeFunkyLibrary): ITcSmTreeItem.ProduceXml(false) returns
        // <TreeItem>...<IECProjectDef><ProjectInfo><Company/><Title/><Version/><DefaultNamespace/>
        // <Author/><Description/><Released/>...</ProjectInfo>...<DevicePlaceholders>...</TreeItem> -
        // six of the eight fields (Company/Title/Version/Released/DefaultNamespace/Author) live there
        // and round-trip through ProduceXml/ConsumeXml. Placeholder and VirtualLibrary
        // ("Enable referenced library") do NOT appear anywhere in this schema - DevicePlaceholders
        // only lists library *references* this project consumes (PlaceholderName/DefaultResolution
        // per referenced library), not this project's own placeholder identity when compiled as a
        // library. Those two exist only in the .plcproj file's <PropertyGroup> - no COM path found
        // (confirmed via reflection over TCatSysManagerLib - no Placeholder/VirtualLibrary property
        // anywhere), so they're read/written by looking at the file directly.

        private static readonly (string XmlName, string FieldName)[] ComMetadataFields =
        {
            ("Company", "Company"),
            ("Title", "Title"),
            ("Version", "Version"),
            ("Released", "Released"),
            ("DefaultNamespace", "DefaultNamespace"),
            ("Author", "Author"),
        };

        private static string ReadXmlField(XElement root, string xmlName)
        {
            return root.Descendants().FirstOrDefault(e => e.Name.LocalName == xmlName)?.Value;
        }

        private static bool? ParseBool(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return null;
            }

            return bool.TryParse(s, out bool result) ? (bool?)result : null;
        }

        /// <summary>Raw ProduceXml dump of the PLC project node - diagnostic for discovering the real
        /// XML shape empirically instead of guessing (same role as GET /solution/tree, but for the
        /// XML TCAI actually produces rather than just the tree's Name/ItemType/SubTypeName).</summary>
        public async Task<string> GetProjectRawXmlAsync(string plcName)
        {
            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return item.ProduceXml(false);
        }

        public async Task<PlcProjectMetadataResponse> GetProjectMetadataAsync(string plcName)
        {
            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string xml;
            try
            {
                xml = item.ProduceXml(false);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to read PLC project metadata: " + ex.Message, "METADATA_READ_FAILED");
            }

            XElement root = XElement.Parse(xml);
            var response = new PlcProjectMetadataResponse
            {
                Company = ReadXmlField(root, "Company"),
                Title = ReadXmlField(root, "Title"),
                Version = ReadXmlField(root, "Version"),
                Released = ParseBool(ReadXmlField(root, "Released")),
                DefaultNamespace = ReadXmlField(root, "DefaultNamespace"),
                Author = ReadXmlField(root, "Author")
            };

            string filePath = await _sysManagerService.GetPlcProjectFilePathAsync(plcName);
            if (filePath != null && File.Exists(filePath))
            {
                XElement fileRoot = XElement.Load(filePath);
                response.Placeholder = ReadXmlField(fileRoot, "Placeholder");
                response.ReferencedLibrary = ParseBool(ReadXmlField(fileRoot, "VirtualLibrary"));
            }

            return response;
        }

        public async Task<SetPlcProjectMetadataResponse> SetProjectMetadataAsync(string plcName, SetPlcProjectMetadataRequest request)
        {
            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string xml;
            try
            {
                xml = item.ProduceXml(false);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to read PLC project metadata: " + ex.Message, "METADATA_READ_FAILED");
            }

            XElement root = XElement.Parse(xml);
            XElement projectInfo = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "ProjectInfo");

            // A freshly-created library project (never touched by the IDE's Properties dialog or a
            // build) produces a completely empty <IECProjectDef /> - no ProjectInfo child at all, not
            // just blank field values. Appending fields onto the bare root TreeItem (the old fallback)
            // produces structurally invalid XML that ConsumeXml rejects ("References node not found!"
            // - confirmed live against a fresh SignalFilters library project). The fix is to build the
            // expected <IECProjectDef><ProjectInfo>...</ProjectInfo></IECProjectDef> nesting ourselves
            // when it's missing, matching the schema seen on projects that already have one.
            if (projectInfo == null)
            {
                XElement iecProjectDef = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "IECProjectDef");
                projectInfo = new XElement("ProjectInfo");
                if (iecProjectDef != null)
                {
                    iecProjectDef.Add(projectInfo);
                }
                else
                {
                    root.Add(new XElement("IECProjectDef", projectInfo));
                }
            }

            var requestValues = new Dictionary<string, string>
            {
                ["Company"] = request.Company,
                ["Title"] = request.Title,
                ["Version"] = request.Version,
                ["Released"] = request.Released?.ToString().ToLowerInvariant(),
                ["DefaultNamespace"] = request.DefaultNamespace,
                ["Author"] = request.Author,
            };

            var updated = new List<string>();
            foreach ((string xmlName, string fieldName) in ComMetadataFields)
            {
                if (!requestValues.TryGetValue(xmlName, out string value) || value == null)
                {
                    continue;
                }

                XElement existing = root.Descendants().FirstOrDefault(e => e.Name.LocalName == xmlName);
                if (existing != null)
                {
                    existing.Value = value;
                }
                else
                {
                    projectInfo.Add(new XElement(xmlName, value));
                }

                updated.Add(fieldName);
            }

            if (updated.Count > 0)
            {
                try
                {
                    item.ConsumeXml(root.ToString());
                }
                catch (Exception ex)
                {
                    throw new ApiException("Failed to apply PLC project metadata: " + ex.Message, "METADATA_UPDATE_FAILED");
                }

                await _sysManagerService.SaveActiveProjectAsync();
            }

            if (request.Placeholder != null || request.ReferencedLibrary.HasValue)
            {
                await SetFileOnlyMetadataAsync(plcName, request, updated);
            }

            PlcProjectMetadataResponse current = await GetProjectMetadataAsync(plcName);
            return new SetPlcProjectMetadataResponse { Metadata = current, Updated = updated };
        }

        /// <summary>
        /// Placeholder/VirtualLibrary have no COM path (see the comment block above) - written
        /// directly to the .plcproj file's &lt;PropertyGroup&gt;. SaveActiveProjectAsync() runs first
        /// so this edit lands on top of VS's current on-disk state (including anything the
        /// ConsumeXml step above just wrote), not stale content. CAVEAT: VS's in-memory project
        /// object does not know this file changed - if anything ELSE mutates and saves this same PLC
        /// project afterward (another POU/GVL/DUT create/edit, another metadata PUT) before the
        /// project is reloaded, VS will silently overwrite this edit back to its prior in-memory
        /// value. Only safe to rely on as the last write before a devenv/solution reload.
        /// </summary>
        private async Task SetFileOnlyMetadataAsync(string plcName, SetPlcProjectMetadataRequest request, List<string> updated)
        {
            string filePath = await _sysManagerService.GetPlcProjectFilePathAsync(plcName);
            if (filePath == null || !File.Exists(filePath))
            {
                throw new ApiException(
                    "Could not resolve the .plcproj file on disk to set Placeholder/ReferencedLibrary.",
                    "METADATA_FILE_NOT_FOUND");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            XElement fileRoot = XElement.Load(filePath);
            XElement propertyGroup = fileRoot.Elements().FirstOrDefault(e => e.Name.LocalName == "PropertyGroup");
            if (propertyGroup == null)
            {
                throw new ApiException($"'{filePath}' has no <PropertyGroup> element.", "METADATA_FILE_INVALID");
            }

            SetFileField(propertyGroup, "Placeholder", request.Placeholder, updated, "Placeholder");
            if (request.ReferencedLibrary.HasValue)
            {
                SetFileField(propertyGroup, "VirtualLibrary", request.ReferencedLibrary.Value.ToString().ToLowerInvariant(), updated, "ReferencedLibrary");
            }

            try
            {
                fileRoot.Save(filePath);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to write .plcproj file: " + ex.Message, "METADATA_FILE_WRITE_FAILED");
            }
        }

        /// <summary>
        /// Adds a library reference (e.g. wiring "SomeFunkyLibrary"/"ClaudeFunkyLibrary" into the
        /// main PLC project's References, matching what "Enable referenced library" + adding it via
        /// the Solution Explorer References node does manually) via
        /// ITcPlcLibraryManager.AddLibrary(name, version, company) - name here is the target's
        /// Placeholder value (GET .../metadata), not necessarily its PLC project name.
        /// </summary>
        public async Task<AddLibraryReferenceResponse> AddLibraryReferenceAsync(string plcName, AddLibraryReferenceRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!(item is ITcPlcLibraryManager libManager))
            {
                throw new ApiException("PLC project node does not support library references.", "LIBRARY_MANAGER_UNAVAILABLE");
            }

            try
            {
                libManager.AddLibrary(request.Name, request.Version ?? "*", request.Company ?? "");
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to add library reference: " + ex.Message, "LIBRARY_REFERENCE_FAILED");
            }

            await _sysManagerService.SaveActiveProjectAsync();

            return new AddLibraryReferenceResponse { Name = request.Name, Version = request.Version, Company = request.Company };
        }

        private static void SetFileField(XElement propertyGroup, string xmlName, string value, List<string> updated, string fieldName)
        {
            if (value == null)
            {
                return;
            }

            XElement existing = propertyGroup.Elements().FirstOrDefault(e => e.Name.LocalName == xmlName);
            if (existing != null)
            {
                existing.Value = value;
            }
            else
            {
                propertyGroup.Add(new XElement(propertyGroup.Name.Namespace + xmlName, value));
            }

            updated.Add(fieldName);
        }
    }
}
