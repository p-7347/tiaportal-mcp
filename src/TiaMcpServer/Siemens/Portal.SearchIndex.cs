using Microsoft.Extensions.Logging;
using Siemens.Engineering.Settings;
using System;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Why: with TIA Portal's setting "Search in project" on, TIA Portal updates its project search
        // index after every change. A long series of changes (CopyHmiScreens making dozens of screens)
        // pays that on every item. The setting is TIA Portal's own (Settings > General), so it is only
        // switched off when a tool is asked to, and always put back; turning it back on makes TIA
        // Portal rebuild the index once.

        /// <summary>
        /// Switches "Search in project" off until the returned object is disposed, then back on.
        /// Returns null when the setting is already off or cannot be read (nothing to restore).
        /// </summary>
        public IDisposable? PauseSearchIndex()
        {
            return Operation.Run(_logger, nameof(PauseSearchIndex), PortalErrorCode.InvalidState, () =>
            {
                var setting = SearchInProjectSetting();

                if (setting == null || setting.Value is not bool on || !on)
                {
                    return (IDisposable?)null;
                }

                setting.Value = false;
                _logger?.LogInformation("'Search in project' switched off for a bulk change");

                return new SearchIndexRestore(this);
            });
        }

        private TiaPortalSetting? SearchInProjectSetting()
        {
            try
            {
                return _portal?.SettingsFolders.Find("General")?.Settings.Find("SearchInProject");
            }
            catch (Exception)
            {
                return null;
            }
        }

        private sealed class SearchIndexRestore : IDisposable
        {
            private Portal? _owner;

            public SearchIndexRestore(Portal owner) => _owner = owner;

            public void Dispose()
            {
                var owner = _owner;
                _owner = null;

                if (owner == null)
                {
                    return;
                }

                Operation.TryRun(owner._logger, "RestoreSearchIndex", () =>
                {
                    var setting = owner.SearchInProjectSetting();

                    if (setting != null)
                    {
                        setting.Value = true;
                    }
                });
            }
        }
    }
}
