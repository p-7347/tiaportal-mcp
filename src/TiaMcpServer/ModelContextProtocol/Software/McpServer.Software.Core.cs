using ModelContextProtocol;
using ModelContextProtocol.Server;
using Siemens.Engineering.Compiler;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        #region plc software

        [McpServerTool(Name = "CompileSoftware", Title = "Compile software", Destructive = false, Idempotent = true, OpenWorld = false),
         Description("Compile the PLC or HMI software and report the compiler messages with the object each belongs to, so errors can be fixed without re-reading the whole PLC. Use after HMI screen or tag changes too: an HMI path (e.g. 'HMI_1/HMI_RT_1') compiles the HMI and returns only its errors and warnings, at most 300. Warnings are reported as a successful compile with detail; only errors fail the call")]
        public static ResponseCompileSoftware CompileSoftware(
            [Description("softwarePath: PLC software, e.g. 'PLC_1', or HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("password: the password to access adminsitration, default: no password")] string password = "",
            [Description("messages: 'all' (default for a PLC) or 'problems' (errors and warnings only, default for an HMI)")] string messages = "",
            [Description("limit: most messages returned (default: all for a PLC, 300 for an HMI; 0 = all). errorCount/warningCount always count everything")] int? limit = null)
        {
            try
            {
                var result = Portal.CompileSoftware(softwarePath, password);

                if (result == null)
                {
                    throw new McpException(
                        $"Failed compiling software '{softwarePath}'. Check that the path names a PLC or HMI software " +
                        "('GetProjectTree' lists them) and, for a safety program, that 'password' is correct.");
                }

                var hmiTarget = Portal.LastCompileTarget;
                var response = BuildCompileResponse(result, softwarePath);
                return TrimCompileMessages(response, messages, limit, hmiTarget);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error compiling software '{softwarePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "CompileCodeBlock", Title = "Compile code block", Destructive = false, Idempotent = true, OpenWorld = false),
         Description("Use after every block change to check it. Compile one code block (OB, FC, FB or DB) instead of the whole PLC, for example right after importing it, and report its compiler messages like 'CompileSoftware' does. Warnings are reported as a successful compile with detail; only errors fail the call")]
        public static ResponseCompileSoftware CompileCodeBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: path of the block below 'Program blocks', e.g. '009_Servo/FB_PitchHome_Inch'")] string blockPath,
            [Description("password: the password to access adminsitration, default: no password")] string password = "")
        {
            try
            {
                var result = Portal.CompileCodeBlock(softwarePath, blockPath, password);

                if (result == null)
                {
                    throw new McpException(
                        $"Failed compiling block '{blockPath}' in '{softwarePath}'. Check the block path ('GetBlocks' lists them) " +
                        "and, for a safety program, that 'password' is correct.");
                }

                return BuildCompileResponse(result, blockPath);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error compiling block '{blockPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// HMI compiles report thousands of messages, mostly information lines: by default only
        /// errors and warnings, at most DefaultListLimit. A PLC compile is returned as before unless
        /// 'messages' or 'limit' is given.
        /// </summary>
        private static ResponseCompileSoftware TrimCompileMessages(ResponseCompileSoftware response, string messages, int? limit, string? hmiTarget)
        {
            var mode = (messages ?? string.Empty).Trim();
            var problemsOnly = mode.Length == 0
                ? hmiTarget != null
                : mode.Equals("problems", StringComparison.OrdinalIgnoreCase) ? true
                : mode.Equals("all", StringComparison.OrdinalIgnoreCase) ? false
                : throw new McpException($"messages '{messages}' is not known; use 'all' or 'problems'.");
            var max = limit ?? (hmiTarget != null ? ResponseCompaction.DefaultListLimit : 0);

            if (max < 0)
            {
                throw new McpException("limit must not be negative.");
            }

            var list = (response.Messages ?? Enumerable.Empty<CompileMessage>()).ToList();
            var total = list.Count;

            var problemErrors = 0;
            var problemWarnings = 0;
            if (problemsOnly)
            {
                list = list.Where(m => string.Equals(m.State, nameof(CompilerResultState.Error), StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(m.State, nameof(CompilerResultState.Warning), StringComparison.OrdinalIgnoreCase))
                    .ToList();
                problemErrors = list.Count(m => string.Equals(m.State, nameof(CompilerResultState.Error), StringComparison.OrdinalIgnoreCase));
                problemWarnings = list.Count - problemErrors;

                // Live (HMI_1, 2026-12-17): 244 warnings, 234 of them the same style-item text with no
                // path. One line per distinct message with its count; errors first.
                list = list
                    .GroupBy(m => (m.State, m.Path, m.Description))
                    .Select(g => new CompileMessage
                    {
                        State = g.Key.State,
                        Path = g.Key.Path,
                        Description = g.Key.Description,
                        Count = g.Count() > 1 ? g.Count() : (int?)null
                    })
                    .OrderBy(m => string.Equals(m.State, nameof(CompilerResultState.Error), StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ToList();
            }

            var kept = list.Count;
            if (max > 0 && list.Count > max)
            {
                list = list.Take(max).ToList();
            }

            response.Messages = list;

            if (hmiTarget != null)
            {
                response.Message += $" (compiled {hmiTarget})";
            }

            if (problemsOnly && (problemErrors > 0 || problemWarnings > 0))
            {
                // TIA's own counts on the result can stay 0 while the message tree holds warnings.
                response.Message += $"; message lines: {problemErrors} error(s), {problemWarnings} warning(s) in {list.Count} distinct line(s)";
            }

            if (list.Count < total)
            {
                response.Message += $" - {list.Count} of {total} message line(s) returned" +
                                    (problemsOnly ? " (errors and warnings only; messages='all' for every line)" : string.Empty) +
                                    (list.Count < kept ? $", cut at limit {max} (limit 0 returns all)" : string.Empty);
            }

            if (response.Meta != null)
            {
                response.Meta["messageCount"] = total;
                response.Meta["returnedMessages"] = list.Count;
                if (problemsOnly)
                {
                    response.Meta["errorLines"] = problemErrors;
                    response.Meta["warningLines"] = problemWarnings;
                }
                if (hmiTarget != null)
                {
                    response.Meta["compiledTarget"] = hmiTarget;
                }
            }

            return response;
        }

        /// <summary>
        /// The structured compile report shared by CompileSoftware and CompileCodeBlock; target
        /// is the software or block path named in the message.
        /// </summary>
        private static ResponseCompileSoftware BuildCompileResponse(CompilerResult result, string target)
        {
            var messages = FlattenCompilerMessages(result.Messages, 0).ToList();
            var state = result.State.ToString();
            var failed = result.State == CompilerResultState.Error;

            var response = new ResponseCompileSoftware
            {
                Message = $"Compiling '{target}' finished with state '{state}': " +
                          $"{result.ErrorCount} error(s), {result.WarningCount} warning(s)",
                State = state,
                ErrorCount = result.ErrorCount,
                WarningCount = result.WarningCount,
                Messages = messages,
                Meta = new JsonObject
                {
                    ["timestamp"] = DateTime.Now,
                    ["success"] = !failed,
                    ["state"] = state,
                    ["errorCount"] = result.ErrorCount,
                    ["warningCount"] = result.WarningCount,
                    ["messageCount"] = messages.Count
                }
            };

            if (failed)
            {
                // Live-tested: throwing here (as this used to) discards the fully-built
                // response - a caller debugging a real compile failure only ever saw up to 5
                // offender lines in the exception text, never the full Messages[]/ErrorCount
                // this method already has in hand. An error-fixing loop needs the actual
                // locations, so return the structured result (success=false in Meta) exactly
                // like the success path, instead of throwing away the detail into a truncated
                // exception string - matching the Failures-surfacing pattern used by the
                // export tools (ExportXmlBlocks/ExportXmlTypes/ExportBlocksAsDocuments) rather
                // than treating "the compile reported errors" as an exceptional condition.
                var offenders = messages
                    .Where(m => string.Equals(m.State, nameof(CompilerResultState.Error), StringComparison.OrdinalIgnoreCase))
                    .Take(5)
                    .Select(m => $"{m.Path}: {m.Description}");

                response.Message = $"Compiling '{target}' failed with {result.ErrorCount} error(s). " +
                                    string.Join(" | ", offenders);
            }

            return response;
        }

        /// <summary>
        /// Walks the recursive CompilerResultMessage tree depth-first. Openness nests messages
        /// per object and then per detail, and the previous implementation discarded all of it
        /// in favour of CompilerResult.ToString().
        /// </summary>
        private static IEnumerable<CompileMessage> FlattenCompilerMessages(CompilerResultMessageComposition? messages, int depth)
        {
            if (messages == null)
            {
                yield break;
            }

            foreach (var message in messages)
            {
                if (message == null)
                {
                    continue;
                }

                yield return new CompileMessage
                {
                    Path = message.Path,
                    State = message.State.ToString(),
                    Description = message.Description,
                    ErrorCount = message.ErrorCount,
                    WarningCount = message.WarningCount,
                    Depth = depth
                };

                foreach (var child in FlattenCompilerMessages(message.Messages, depth + 1))
                {
                    yield return child;
                }
            }
        }

        #endregion
    }
}
