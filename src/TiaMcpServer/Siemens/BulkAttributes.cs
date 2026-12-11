using Siemens.Engineering;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.Siemens
{
    // Reads many attributes of one object in a single Openness round trip.
    //
    // Why: every GetAttribute is a separate call into the TIA Portal process. The HMI copy, style
    // and property tools read every attribute of every item and its parts, so a screen with a few
    // hundred items costs tens of thousands of calls. IEngineeringObject.GetAttributes(names) reads
    // the same values in one call.
    //
    // The batch call is all-or-nothing: if any one attribute cannot be read in the object's current
    // state, it throws (or returns a list of the wrong size). Then every name is read on its own,
    // exactly as before, so a single faulty attribute still only skips itself.
    //
    // Deliberately not GetAttributes(AttributeAccessOptions): it returns a different attribute set
    // and formats some enum values differently, so its output would not match the old tool replies.
    internal static class BulkAttributes
    {
        internal readonly struct Read
        {
            public Read(object? value, Exception? error)
            {
                Value = value;
                Error = error;
            }

            public object? Value { get; }

            /// <summary>Set when the attribute could not be read; Value is then null.</summary>
            public Exception? Error { get; }
        }

        /// <summary>The values of the given attributes, in the same order as the names.</summary>
        public static Read[] Get(IEngineeringObject source, IReadOnlyList<string> names)
        {
            var result = new Read[names.Count];

            if (names.Count == 0)
            {
                return result;
            }

            if (names.Count > 1)
            {
                List<object?>? batch = null;

                try
                {
                    if (source.GetAttributes(names) is IEnumerable values)
                    {
                        batch = values.Cast<object?>().ToList();
                    }
                }
                catch (Exception)
                {
                    // one of the attributes is not readable right now: read them one by one below
                }

                if (batch != null && batch.Count == names.Count)
                {
                    for (var i = 0; i < names.Count; i++)
                    {
                        result[i] = new Read(batch[i], null);
                    }

                    return result;
                }
            }

            for (var i = 0; i < names.Count; i++)
            {
                try
                {
                    result[i] = new Read(source.GetAttribute(names[i]), null);
                }
                catch (Exception ex)
                {
                    result[i] = new Read(null, ex);
                }
            }

            return result;
        }
    }
}
