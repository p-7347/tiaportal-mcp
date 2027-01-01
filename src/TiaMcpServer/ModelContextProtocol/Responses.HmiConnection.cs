using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public class ResponseHmiConnectionWrite : ResponseMessage
    {
        public Portal.HmiConnectionState? Before { get; set; }
        public Portal.HmiConnectionState? After { get; set; }
        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }
}
