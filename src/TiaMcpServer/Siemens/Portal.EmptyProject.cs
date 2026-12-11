using Siemens.Engineering;
using System;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Why: Openness cannot see the parts of a project that belong to a TIA Portal product it
        // does not have (not installed for this Openness version, e.g. a V21 build on a PC without
        // the project's WinCC Unified/Safety/Startdrive package). Opening such a project throws
        // MissingProductsException; attaching to one already open in TIA Portal throws nothing and
        // every list is simply empty. Both looked like "the project has no devices".

        /// <summary>Appended where a project shows no devices or PLC software.</summary>
        public const string EmptyProjectHint =
            "If TIA Portal shows devices in this project, Openness cannot see them: a TIA Portal product the project uses " +
            "(e.g. WinCC Unified, STEP 7 Safety, Startdrive) is missing for this server's Openness version, or the exe was built for " +
            "another TIA Portal version (V20 vs V21). 'Doctor' shows the versions.";

        /// <summary>A plain explanation when opening failed because a product is missing, otherwise null.</summary>
        public static string? DescribeMissingProducts(Exception? ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                if (current is MissingProductsException)
                {
                    return "TIA Portal cannot open this project through Openness: a TIA Portal product it uses is missing (" + current.Message + "). " +
                           "Install that product for this TIA Portal version, or use the server build for the TIA Portal version the project was saved with.";
                }
            }

            return null;
        }
    }
}
