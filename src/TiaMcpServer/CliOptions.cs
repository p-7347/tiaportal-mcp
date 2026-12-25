namespace TiaMcpServer
{
    public class CliOptions
    {
        public int? TiaMajorVersion { get; set; }
        public int? Logging { get; set; } // "stdio" or "http"
        public bool Doctor { get; set; } // print environment diagnostics and exit
        public bool AllowWrite { get; set; } // register the project-mutating tools
        public string? ProjectPath { get; set; } // preset for the 'path' tool argument (project file)
        public string? SoftwarePath { get; set; } // preset for the 'softwarePath' tool argument
        public string? ExportPath { get; set; } // preset for the 'exportPath' tool argument
        public bool? PreservePath { get; set; } // preset for the 'preservePath' tool argument
        public bool? WithDependencies { get; set; } // preset for the 'withDependencies' tool argument
        public string? BackupPath { get; set; } // folder for the XML backups taken before delete/replace
        public string? Tools { get; set; } // optional tool name filter, see ModelContextProtocol.ToolFilter
        public bool CacheWarmup { get; set; } // background fill of the code search cache after Connect (off by default)
        public bool NoCacheWarmup { get; set; } // kept for old configs: off, also wins over --cache-warmup

        public static CliOptions ParseArgs(string[] args)
        {
            var options = new CliOptions();
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "-tia-major-version":
                    case "--tia-major-version":
                        if (i + 1 < args.Length && int.TryParse(args[i + 1], out int v))
                        {
                            options.TiaMajorVersion = v;
                            i++;
                        }
                        break;

                    case "-doctor":
                    case "--doctor":
                        options.Doctor = true;
                        break;

                    case "-allow-write":
                    case "--allow-write":
                        options.AllowWrite = true;
                        break;

                    case "-project-path":
                    case "--project-path":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                        {
                            options.ProjectPath = args[++i];
                        }
                        break;

                    case "-software-path":
                    case "--software-path":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                        {
                            options.SoftwarePath = args[++i];
                        }
                        break;

                    case "-export-path":
                    case "--export-path":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                        {
                            options.ExportPath = args[++i];
                        }
                        break;

                    case "-preserve-path":
                    case "--preserve-path":
                        if (i + 1 < args.Length && bool.TryParse(args[i + 1], out bool p))
                        {
                            options.PreservePath = p;
                            i++;
                        }
                        break;

                    case "-with-dependencies":
                    case "--with-dependencies":
                        if (i + 1 < args.Length && bool.TryParse(args[i + 1], out bool d))
                        {
                            options.WithDependencies = d;
                            i++;
                        }
                        break;

                    case "-backup-path":
                    case "--backup-path":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                        {
                            options.BackupPath = args[++i];
                        }
                        break;

                    case "-cache-warmup":
                    case "--cache-warmup":
                        options.CacheWarmup = true;
                        break;

                    case "-no-cache-warmup":
                    case "--no-cache-warmup":
                        options.NoCacheWarmup = true;
                        break;

                    case "-tools":
                    case "--tools":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                        {
                            options.Tools = args[++i];
                        }
                        break;

                    case "-logging":
                    case "--logging":
                        if (i + 1 < args.Length && int.TryParse(args[i + 1], out int l))
                        {
                            options.Logging = l;
                            i++;
                        }
                        break;
                }
            }
            return options;
        }
    }
}
