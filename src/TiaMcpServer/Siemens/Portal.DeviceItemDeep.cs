using Siemens.Engineering.HW;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Deeper fallback for GetDeviceItem when GetDeviceItemByPath (device + first-level item)
        // finds nothing. Live V20 (ET 200SP stations under 'Ungrouped devices'): a module such as
        // 'F-DI 8x24VDC HF_2' could not be reached at all. Accepted forms:
        //   'ET 200SP station_2/F-DI 8x24VDC HF_2'    device name, then item names at any depth
        //   'IO_Station_2/F-DI 8x24VDC HF_2'           station head (IM) name as GetIoMap shows it;
        //                                              the module is a sibling of the head, so a
        //                                              segment not found below the previous one is
        //                                              looked for in the whole device.
        // The first match (breadth first, FindDeviceItemBelow in Portal.Network.cs) wins, so give
        // enough segments when names repeat.

        private DeviceItem? FindDeviceItemDeep(string deviceItemPath)
        {
            if (_project is null)
            {
                return null;
            }

            var segments = deviceItemPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                return null;
            }

            // 1) A device name (may contain '/') followed by item names.
            for (int k = segments.Length - 1; k >= 1; k--)
            {
                var device = FindDeviceByFullName(string.Join("/", segments.Take(k)));
                if (device == null)
                {
                    continue;
                }

                var item = WalkDeviceItems(device, null, segments.Skip(k).ToArray());
                if (item != null)
                {
                    return item;
                }
            }

            // 2) Starts with an item name (station head, module): search every device.
            foreach (var device in GetDevices())
            {
                try
                {
                    var first = FindDeviceItemBelow(device.DeviceItems, segments[0]);
                    if (first == null)
                    {
                        continue;
                    }

                    var item = segments.Length == 1 ? first : WalkDeviceItems(device, first, segments.Skip(1).ToArray());
                    if (item != null)
                    {
                        return item;
                    }
                }
                catch
                {
                    // A device whose items cannot be walked (missing GSD, option package): skip it.
                }
            }

            return null;
        }

        private static DeviceItem? WalkDeviceItems(Device device, DeviceItem? start, string[] segments)
        {
            var current = start;

            foreach (var segment in segments)
            {
                var found = FindDeviceItemBelow(current != null ? current.DeviceItems : device.DeviceItems, segment);

                if (found == null && current != null)
                {
                    found = FindDeviceItemBelow(device.DeviceItems, segment);
                }

                if (found == null)
                {
                    return null;
                }

                current = found;
            }

            return current;
        }

        /// <summary>
        /// Channels of a device item and of its sub-items (one level; on S7-1500/ET 200SP modules
        /// the channels often sit on the submodule of the same name), with the name of the item
        /// that owns each channel.
        /// </summary>
        public static List<(string Owner, Channel Channel)> GetDeviceItemChannels(DeviceItem item)
        {
            var result = new List<(string, Channel)>();

            void Add(DeviceItem owner)
            {
                try
                {
                    foreach (Channel channel in owner.Channels)
                    {
                        result.Add((owner.Name, channel));
                    }
                }
                catch
                {
                    // no channel support on this item
                }
            }

            Add(item);

            try
            {
                foreach (DeviceItem child in item.DeviceItems)
                {
                    Add(child);
                }
            }
            catch
            {
                // no sub-items
            }

            return result;
        }
    }
}
