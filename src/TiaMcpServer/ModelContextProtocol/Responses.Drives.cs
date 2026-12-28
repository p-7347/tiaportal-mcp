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
}
