using System.Collections.Generic;

namespace TiaMcpServer.ModelContextProtocol
{
    public class ResponseDriveParameters : ResponseMessage
    {
        /// <summary>The drives read; 'values' in each row are in this order.</summary>
        public List<string> Drives { get; set; } = new List<string>();

        /// <summary>Parameters read per drive.</summary>
        public int Compared { get; set; }

        /// <summary>Parameters with the same value in every drive.</summary>
        public int Same { get; set; }

        public List<ResponseDriveParameterRow> Rows { get; set; } = new List<ResponseDriveParameterRow>();

        public List<string>? Notes { get; set; }

        public string? StoppedReason { get; set; }
    }

    public class ResponseDriveParameterRow
    {
        /// <summary>Parameter name, e.g. "p1082" or "r945[0]".</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Parameter description, e.g. "Maximum velocity".</summary>
        public string? Text { get; set; }

        public string? Unit { get; set; }
        public string? Min { get; set; }
        public string? Max { get; set; }

        /// <summary>One value per drive; "(none)" when that drive has no such parameter.</summary>
        public List<string?> Values { get; set; } = new List<string?>();

        /// <summary>Enum label of each value, when the parameter has an enum list.</summary>
        public List<string?>? Texts { get; set; }
    }

    public class ResponseDriveParametersSet : ResponseMessage
    {
        public List<string> Drives { get; set; } = new List<string>();

        /// <summary>Values that changed (at most 300 listed).</summary>
        public List<ResponseDriveParameterChange> Changes { get; set; } = new List<ResponseDriveParameterChange>();

        /// <summary>Values that already were as given.</summary>
        public int Unchanged { get; set; }

        public List<string>? Notes { get; set; }
        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }

    public class ResponseDriveParameterChange
    {
        public string Drive { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? OldValue { get; set; }
        public string? NewValue { get; set; }

        /// <summary>Enum label of the new value, when the parameter has one.</summary>
        public string? NewText { get; set; }
    }
}
