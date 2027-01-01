using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.UI.ScreenGroup;
using Siemens.Engineering.HmiUnified.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // WinCC Unified screen groups (the folders under "Screens"): create and delete, and the
        // screen composition of a group path for CreateHmiScreen / CopyHmiScreen(s) 'groupPath'.
        // Openness V20 cannot move a screen to another group: copy it into the group and delete
        // the original instead.

        public string CreateHmiScreenGroup(string softwarePath, string parentGroupPath, string name)
        {
            return Operation.Run(_logger, nameof(CreateHmiScreenGroup), PortalErrorCode.CreateFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    name = (name ?? string.Empty).Trim();
                    EnsureValidName(name);

                    var groups = string.IsNullOrWhiteSpace(parentGroupPath)
                        ? hmi.ScreenGroups
                        : RequireHmiScreenGroup(hmi, parentGroupPath).Groups;

                    if (groups.Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"The screen group '{name}' already exists there.");
                    }

                    return HmiScreenGroupPath(groups.Create(name));
                },
                ("softwarePath", softwarePath), ("parentGroupPath", parentGroupPath), ("name", name));
        }

        /// <summary>Deletes an empty screen group; a group with screens or subgroups is refused.</summary>
        public string DeleteHmiScreenGroup(string softwarePath, string groupPath)
        {
            return Operation.Run(_logger, nameof(DeleteHmiScreenGroup), PortalErrorCode.DeleteFailed,
                () =>
                {
                    var group = RequireHmiScreenGroup(RequireHmiSoftware(softwarePath), groupPath);
                    if (group.Screens.Count > 0 || group.Groups.Count > 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"Screen group '{groupPath}' is not empty ({group.Screens.Count} screen(s), {group.Groups.Count} group(s)); nothing was deleted. " +
                            "Delete or copy out its screens first ('DeleteHmiScreen' backs each one up).");
                    }

                    var path = HmiScreenGroupPath(group);
                    group.Delete();
                    return path;
                },
                ("softwarePath", softwarePath), ("groupPath", groupPath));
        }

        /// <summary>The screens of a group path ('Station' or 'Station/Unit_1'); empty = top level.</summary>
        private static HmiScreenComposition ScreensOfGroup(HmiSoftware hmi, string? groupPath) =>
            string.IsNullOrWhiteSpace(groupPath) ? hmi.Screens : RequireHmiScreenGroup(hmi, groupPath!).Screens;

        private static HmiScreenGroup RequireHmiScreenGroup(HmiSoftware hmi, string groupPath)
        {
            var parts = groupPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
            HmiScreenGroup? current = parts.Count == 0 ? null : hmi.ScreenGroups.FirstOrDefault(g => g.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
            for (var i = 1; i < parts.Count && current != null; i++)
            {
                current = current.Groups.FirstOrDefault(g => g.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase));
            }

            return current ?? throw new PortalException(PortalErrorCode.NotFound,
                $"HMI screen group '{groupPath}' not found. Groups: {string.Join(", ", AllScreenGroupPaths(hmi.ScreenGroups).DefaultIfEmpty("(none)"))}. Create one with 'CreateHmiScreenGroup'.");
        }

        /// <summary>Group path of the screen's folder, or null at the top level.</summary>
        public static string? HmiScreenGroupOf(HmiScreen screen) =>
            screen.Parent is HmiScreenGroup group ? HmiScreenGroupPath(group) : null;

        private static IEnumerable<string> AllScreenGroupPaths(HmiScreenGroupComposition groups) =>
            groups.SelectMany(g => new[] { HmiScreenGroupPath(g) }.Concat(AllScreenGroupPaths(g.Groups)));

        private static string HmiScreenGroupPath(HmiScreenGroup group)
        {
            var parts = new List<string> { group.Name };
            var parent = group.Parent;
            while (parent is HmiScreenGroup outer)
            {
                parts.Insert(0, outer.Name);
                parent = outer.Parent;
            }

            return string.Join("/", parts);
        }
    }
}
