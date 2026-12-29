using System.Collections.Generic;

namespace TiaMcpServer.ModelContextProtocol
{
    public class ResponseTechnologyObjects : ResponseMessage
    {
        public List<ResponseTechnologyObject> Items { get; set; } = new List<ResponseTechnologyObject>();
    }

    public class ResponseTechnologyObject
    {
        /// <summary>Group path plus name, e.g. "Axes/Axis_1"; pass it as 'objectPath'.</summary>
        public string Path { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        /// <summary>System library element, e.g. TO_PositioningAxis, TO_ExternalEncoder, PID_Compact.</summary>
        public string? Type { get; set; }

        public string? Version { get; set; }
    }

    public class ResponseTechnologyObjectParameters : ResponseMessage
    {
        public ResponseTechnologyObject Object { get; set; } = new ResponseTechnologyObject();

        /// <summary>Parameters looked at (all of them unless the walk stopped early).</summary>
        public int Total { get; set; }

        /// <summary>Parameters matching 'regexName', before 'maxParameters' cuts the list.</summary>
        public int Matched { get; set; }

        public List<ResponseTechnologyObjectParameter> Parameters { get; set; } = new List<ResponseTechnologyObjectParameter>();

        public string? StoppedReason { get; set; }

        /// <summary>Only with 'includeConnections'.</summary>
        public ResponseTechnologyObjectConnections? Connections { get; set; }
    }

    public class ResponseTechnologyObjectParameter
    {
        public string Name { get; set; } = string.Empty;

        public string? Value { get; set; }

        /// <summary>Meaning of a coded value of an axis (e.g. "Negative direction"), when known.</summary>
        public string? ValueText { get; set; }

        public string? Error { get; set; }
    }

    public class ResponseTechnologyObjectParameterSet : ResponseMessage
    {
        public string ObjectPath { get; set; } = string.Empty;

        public string ParameterName { get; set; } = string.Empty;

        public string? OldValue { get; set; }

        /// <summary>Read back from TIA Portal after the write.</summary>
        public string? NewValue { get; set; }
    }

    public class ResponseTechnologyObjectConnections
    {
        /// <summary>Drive (actor), each sensor, torque or encoder interface.</summary>
        public List<ResponseTechnologyObjectInterface> Interfaces { get; set; } = new List<ResponseTechnologyObjectInterface>();

        /// <summary>Leading axes of a synchronous axis by coupling; absent for other objects.</summary>
        public List<string>? SetPointCoupling { get; set; }
        public List<string>? ActualValueCoupling { get; set; }
        public List<string>? DelayedCoupling { get; set; }

        public List<string>? Notes { get; set; }
    }

    public class ResponseTechnologyObjectInterface
    {
        /// <summary>"Drive", "Sensor[1]", "Torque" or "Encoder".</summary>
        public string Role { get; set; } = string.Empty;
        public bool? IsConnected { get; set; }

        /// <summary>Module or telegram with input and output addresses, as "Device/Module/Submodule".</summary>
        public string? Module { get; set; }
        public string? InputModule { get; set; }
        public string? OutputModule { get; set; }
        public string? InputAddress { get; set; }
        public string? OutputAddress { get; set; }
        public string? Channel { get; set; }
        public string? Tag { get; set; }
        public string? DbMember { get; set; }
        public int? SensorIndexInActorTelegram { get; set; }
        public string? ConnectOption { get; set; }
        public string? Error { get; set; }
    }

    public class ResponseTechnologyObjectCompare : ResponseMessage
    {
        /// <summary>The compared objects; 'values' in each row are in this order.</summary>
        public List<ResponseTechnologyObject> Objects { get; set; } = new List<ResponseTechnologyObject>();

        /// <summary>Parameters compared (from the first object, filtered by 'regexName').</summary>
        public int Compared { get; set; }

        /// <summary>Parameters with the same value in every object.</summary>
        public int Same { get; set; }

        public List<ResponseTechnologyObjectCompareRow> Rows { get; set; } = new List<ResponseTechnologyObjectCompareRow>();

        public string? StoppedReason { get; set; }
    }

    public class ResponseTechnologyObjectCompareRow
    {
        public string Name { get; set; } = string.Empty;

        /// <summary>One value per object; "(none)" when the object has no such parameter.</summary>
        public List<string?> Values { get; set; } = new List<string?>();

        /// <summary>Meaning of each coded value, when known.</summary>
        public List<string?>? Texts { get; set; }
    }

    public class ResponseTechnologyObjectParametersSet : ResponseMessage
    {
        public List<ResponseTechnologyObjectParameterChange> Changes { get; set; } = new List<ResponseTechnologyObjectParameterChange>();
        public List<string>? Backups { get; set; }
        public List<string>? BackupWarnings { get; set; }
    }

    public class ResponseTechnologyObjectParameterChange
    {
        public string ObjectPath { get; set; } = string.Empty;
        public string ParameterName { get; set; } = string.Empty;
        public string? OldValue { get; set; }
        public string? NewValue { get; set; }
        public string? NewValueText { get; set; }
    }

    public class ResponseTechnologyObjectLeadingAxis : ResponseMessage
    {
        public string ObjectPath { get; set; } = string.Empty;
        public string LeadingAxis { get; set; } = string.Empty;
        public string Coupling { get; set; } = string.Empty;
        public bool Changed { get; set; }

        /// <summary>Leading axes after the call.</summary>
        public List<string> SetPointCoupling { get; set; } = new List<string>();
        public List<string>? ActualValueCoupling { get; set; }
        public List<string>? DelayedCoupling { get; set; }

        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }

    public class ResponseTechnologyObjectDriveConnection : ResponseMessage
    {
        public string ObjectPath { get; set; } = string.Empty;
        public string Interface { get; set; } = string.Empty;
        public string? Device { get; set; }
        public string? Telegram { get; set; }
        public bool Changed { get; set; }
        public ResponseTechnologyObjectInterface? Before { get; set; }
        public ResponseTechnologyObjectInterface? After { get; set; }
        public List<string>? OtherAxesOnDrive { get; set; }
        public List<string>? Notes { get; set; }
        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }

    public class ResponseTechnologyObjectCreated : ResponseMessage
    {
        public ResponseTechnologyObject Object { get; set; } = new ResponseTechnologyObject();
        public List<string>? CreatedGroups { get; set; }
    }

    public class ResponseTechnologyObjectDeleted : ResponseMessage
    {
        public ResponseTechnologyObject Object { get; set; } = new ResponseTechnologyObject();

        /// <summary>Synchronous axes that lost this object as a leading value.</summary>
        public List<string>? WasLeadingFor { get; set; }

        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }
}
