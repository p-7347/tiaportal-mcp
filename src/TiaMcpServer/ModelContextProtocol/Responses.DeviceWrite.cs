namespace TiaMcpServer.ModelContextProtocol
{
    // DeleteDevice has its own dry-run/confirm shape (unlike ResponseDeleted) - hardware config
    // deletes are more expensive to recover from than a block/tag, so this reports what would be
    // deleted without executing unless confirm=true.
    public class ResponseDeviceDelete : ResponseMessage
    {
        public bool Executed { get; set; }
        public string? DevicePath { get; set; }
        public string? DeviceName { get; set; }
        public string? TypeName { get; set; }

        /// <summary>CAx (.aml) export of the device taken just before the delete.</summary>
        public string? Backup { get; set; }

        /// <summary>Why no backup was written, or what it does not contain.</summary>
        public string? BackupWarning { get; set; }
    }
}
