using System.Collections.Generic;

namespace TiaMcpServer.ModelContextProtocol
{
    public class ResponseDeviceCompareRow
    {
        public string? Key { get; set; }
        public List<string?>? Values { get; set; }
    }

    public class ResponseDeviceCompare : ResponseMessage
    {
        public List<string>? Items { get; set; }
        public int Compared { get; set; }
        public int Same { get; set; }
        public List<ResponseDeviceCompareRow>? Rows { get; set; }
        public List<string>? Warnings { get; set; }
    }

    public class ResponseDeviceAttrChange
    {
        public string? Path { get; set; }
        public string? Target { get; set; }
        public string? Name { get; set; }
        public string? OldValue { get; set; }
        public string? NewValue { get; set; }
        public string? ReadBack { get; set; }
        public string? Note { get; set; }
    }

    public class ResponseDeviceWrite : ResponseMessage
    {
        public bool Executed { get; set; }
        public List<ResponseDeviceAttrChange>? Changes { get; set; }
        public int Unchanged { get; set; }
        public List<string>? Problems { get; set; }
        public List<string>? Warnings { get; set; }
        public List<string>? Skipped { get; set; }
        public string? Backup { get; set; }
    }

    public class ResponsePlugDeviceItem : ResponseMessage
    {
        public bool Executed { get; set; }
        public string? Name { get; set; }
        public string? TypeIdentifier { get; set; }
        public int Position { get; set; }
        public List<string>? Addresses { get; set; }
    }

    public class ResponseDeleteDeviceItem : ResponseMessage
    {
        public bool Executed { get; set; }
        public string? Name { get; set; }
        public string? TypeIdentifier { get; set; }
        public int Position { get; set; }
        public List<string>? Addresses { get; set; }
        public List<string>? Tags { get; set; }
        public string? Backup { get; set; }
    }

    public class ResponseChangeDeviceItemType : ResponseMessage
    {
        public bool Executed { get; set; }
        public string? OldType { get; set; }
        public string? NewType { get; set; }
        public List<string>? Addresses { get; set; }

        /// <summary>JSON snapshot of the module's parameters taken just before the change.</summary>
        public string? Backup { get; set; }
    }
}
