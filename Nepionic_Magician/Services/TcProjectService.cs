using System;
using System.IO;
using System.Threading.Tasks;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using TCatSysManagerLib;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// Creates a brand-new VS solution + TwinCAT XAE project + PLC project, bundled into one call -
    /// matches the actual workflow ("give me a working PLC-capable project from nothing" is one
    /// logical step). POU/GVL/DUT content creation lives in TcPlcCodeService, a separate, finer-
    /// grained concern.
    /// </summary>
    internal sealed class TcProjectService
    {
        private static readonly string ProjectTemplatePath =
            @"C:\Program Files (x86)\Beckhoff\TwinCAT\3.1\Components\Base\PrjTemplate\TwinCAT Project.tsproj";

        /// <summary>Standalone "TwinCAT PLC Project" template - a whole top-level VS project (.tspproj)
        /// containing just a PLC project, no I/O config - distinct from ProjectTemplatePath above
        /// (the full TwinCAT XAE project). This is how a referenceable library project (e.g. the
        /// user's manually-created "SomeLibrary"/"SomeFunkyLibrary") gets created.</summary>
        private static readonly string LibraryProjectTemplatePath =
            @"C:\Program Files (x86)\Beckhoff\TwinCAT\3.1\Components\Base\PlcTemplate\TwinCAT PLC Project.tspproj";

        private readonly TcSysManagerService _sysManagerService;

        public TcProjectService(TcSysManagerService sysManagerService)
        {
            _sysManagerService = sysManagerService;
        }

        public async Task<CreateSolutionResponse> CreateSolutionAsync(CreateSolutionRequest request)
        {
            string solutionDir = Path.Combine(request.Path, request.Name);
            string solutionFile = Path.Combine(solutionDir, request.Name + ".sln");

            if (Directory.Exists(solutionDir))
            {
                throw new ApiException($"'{solutionDir}' already exists.", "SOLUTION_ALREADY_EXISTS");
            }

            if (!File.Exists(ProjectTemplatePath))
            {
                throw new ApiException($"TwinCAT project template not found at '{ProjectTemplatePath}'.", "TEMPLATE_NOT_FOUND");
            }

            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                // EnvDTE's Solution.Create does not create the destination folder itself (confirmed
                // empirically - it throws HRESULT 0x80070003/ERROR_PATH_NOT_FOUND against a
                // not-yet-existing directory), unlike what its name suggests.
                Directory.CreateDirectory(solutionDir);

                // Synchronous, blocks the UI thread while creating - expected, matches manual
                // "New Project" behavior (same caveat already accepted for BuildAsync()).
                dte.Solution.Create(solutionDir, request.Name);

                string projectDir = Path.Combine(solutionDir, request.Name);
                Project tcProject = dte.Solution.AddFromTemplate(ProjectTemplatePath, projectDir, request.Name, false);

                ITcSysManager3 sysManager = null;
                for (int attempt = 0; attempt < 10 && sysManager == null; attempt++)
                {
                    sysManager = tcProject.Object as ITcSysManager3;
                    if (sysManager == null)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500));
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    }
                }

                if (sysManager == null)
                {
                    throw new ApiException(
                        "TwinCAT project was created but ITcSysManager3 could not be obtained from it.",
                        "SYSMANAGER_UNAVAILABLE");
                }

                ITcSmTreeItem tipc = sysManager.LookupTreeItem("TIPC");
                if (tipc == null)
                {
                    throw new ApiException("Created project has no TIPC node.", "PLC_PROJECT_CREATE_FAILED");
                }

                ITcSmTreeItem plcProject;
                try
                {
                    plcProject = tipc.CreateChild(request.Name + "_Plc", 0, "", "Standard PLC Template");
                }
                catch (Exception ex)
                {
                    throw new ApiException("Solution created but PLC project creation failed: " + ex.Message, "PLC_PROJECT_CREATE_FAILED");
                }

                tcProject.Save();
                dte.Solution.SaveAs(solutionFile);

                return new CreateSolutionResponse
                {
                    Solution = solutionFile,
                    Project = tcProject.FullName,
                    PlcProject = SafePathName(plcProject),
                    PlcProjectSubTypeName = SafeSubTypeName(plcProject)
                };
            }
            catch (Exception ex)
            {
                CleanupPartialSolution(solutionDir);

                if (ex is ApiException)
                {
                    throw;
                }

                throw new ApiException("Failed to create solution: " + ex.Message, "SOLUTION_CREATE_FAILED");
            }
        }

        /// <summary>
        /// Adds a standalone PLC library project (its own top-level VS project) to the currently
        /// open solution - the from-scratch equivalent of File > New Project > TwinCAT PLC Project.
        /// UNVERIFIED against real hardware as of this writing whether the template auto-creates a
        /// PLC project under TIPC or leaves it empty (handles both: renames if one exists, creates
        /// one via "Standard PLC Template" if not) - see nepionic-magician skill notes.
        /// </summary>
        public async Task<CreateLibraryProjectResponse> AddLibraryProjectAsync(CreateLibraryProjectRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            string plcName = string.IsNullOrWhiteSpace(request.PlcName) ? request.Name : request.PlcName;

            if (!File.Exists(LibraryProjectTemplatePath))
            {
                throw new ApiException($"TwinCAT PLC Project template not found at '{LibraryProjectTemplatePath}'.", "TEMPLATE_NOT_FOUND");
            }

            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (dte.Solution?.FullName == null || !dte.Solution.IsOpen)
            {
                throw new ApiException("No open solution to add the library project to.", "NO_SOLUTION");
            }

            string solutionDir = Path.GetDirectoryName(dte.Solution.FullName);
            string projectDir = Path.Combine(solutionDir, request.Name);

            if (Directory.Exists(projectDir))
            {
                throw new ApiException($"'{projectDir}' already exists.", "PROJECT_ALREADY_EXISTS");
            }

            try
            {
                Project tcProject = dte.Solution.AddFromTemplate(LibraryProjectTemplatePath, projectDir, request.Name, false);

                ITcSysManager3 sysManager = null;
                for (int attempt = 0; attempt < 10 && sysManager == null; attempt++)
                {
                    sysManager = tcProject.Object as ITcSysManager3;
                    if (sysManager == null)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500));
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    }
                }

                if (sysManager == null)
                {
                    throw new ApiException(
                        "Library project was created but ITcSysManager3 could not be obtained from it.",
                        "SYSMANAGER_UNAVAILABLE");
                }

                ITcSmTreeItem tipc = sysManager.LookupTreeItem("TIPC");
                if (tipc == null)
                {
                    throw new ApiException("Created project has no TIPC node.", "PLC_PROJECT_CREATE_FAILED");
                }

                ITcSmTreeItem plcProject;
                if (tipc.ChildCount >= 1)
                {
                    // Template already created a default PLC project - rename it to the requested name.
                    plcProject = tipc.Child[1];
                    if (!string.Equals(plcProject.Name, plcName, StringComparison.OrdinalIgnoreCase))
                    {
                        plcProject.Name = plcName;
                    }
                }
                else
                {
                    plcProject = tipc.CreateChild(plcName, 0, "", "Standard PLC Template");
                }

                tcProject.Save();

                // AddFromTemplate only adds the project to the in-memory solution - confirmed
                // empirically (mirrors the earlier-discovered POU/GVL disk-save gotcha, but at the
                // solution level this time): without an explicit Solution.Save(), the .sln file on
                // disk never gets the new project's reference, so it silently vanishes from the
                // solution on the next devenv restart even though its own .tspproj file is saved and
                // still sitting on disk, orphaned.
                dte.Solution.SaveAs(dte.Solution.FullName);

                return new CreateLibraryProjectResponse
                {
                    Project = tcProject.FullName,
                    PlcName = plcProject.Name,
                    PlcProject = SafePathName(plcProject),
                    PlcProjectSubTypeName = SafeSubTypeName(plcProject)
                };
            }
            catch (Exception ex)
            {
                CleanupPartialSolution(projectDir);

                if (ex is ApiException)
                {
                    throw;
                }

                throw new ApiException("Failed to create library project: " + ex.Message, "LIBRARY_PROJECT_CREATE_FAILED");
            }
        }

        private static void CleanupPartialSolution(string solutionDir)
        {
            try
            {
                if (Directory.Exists(solutionDir))
                {
                    Directory.Delete(solutionDir, true);
                }
            }
            catch
            {
                // best-effort cleanup only - don't mask the original failure with a cleanup failure
            }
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
    }
}
