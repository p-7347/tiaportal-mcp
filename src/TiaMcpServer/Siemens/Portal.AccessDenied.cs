using Siemens.Engineering;
using System;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Why: when TIA Portal refuses this exe (the Openness access prompt was answered 'No', or
        // declined three times), Openness throws EngineeringSecurityException. It reached the client
        // as "Unexpected error connecting" or "run Doctor", and Doctor only checks the user group, so
        // people new to the server (colleagues setting it up) retried or reinstalled instead of
        // answering the prompt.

        /// <summary>
        /// A plain explanation when the attach failed because TIA Portal refused Openness access,
        /// otherwise null.
        /// </summary>
        public static string? DescribeAccessDenied(Exception? ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                if (current is EngineeringSecurityException)
                {
                    return "TIA Portal refused Openness access for this server (EngineeringSecurityException: " + current.Message + "). " +
                           "Usually its 'Openness access' prompt was answered 'No' or declined 3 times. Call 'Connect' again and answer the prompt " +
                           "in TIA Portal with 'Yes' (allow once) or 'Yes to all' (always allow this exe; a rebuilt exe is asked again). " +
                           "If no prompt appears: the Windows user must be in the group 'Siemens TIA Openness' (sign out and in after adding it; " +
                           "'Doctor' checks this), and the server must not run as a Windows service or the local system account.";
                }
            }

            return null;
        }
    }
}
