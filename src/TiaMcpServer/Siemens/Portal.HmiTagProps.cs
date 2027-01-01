using Siemens.Engineering;
using Siemens.Engineering.HmiUnified.HmiTags;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using HmiRange = Siemens.Engineering.HmiUnified.HmiTags.Range;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // The HMI tag properties beyond name / data type / connection / PLC tag that
        // CreateHmiTags and UpdateHmiTags take: acquisition, persistence, initial value, comment,
        // linear scaling, limits and substitute value. All are plain HmiTag attributes in Openness
        // V20, or attributes of its parts InitialMinValue / InitialMaxValue (Range) and
        // SubstituteValue.
        //
        // Every value is text in the tool arguments. A value equal to the current one is not
        // written, so a DeleteHmiTags backup can be given back to CreateHmiTags without touching
        // fields TIA Portal has disabled for that tag (it refuses any write to a disabled field
        // and the whole call is undone). For the same reason scaling values are only written
        // while linear scaling is on, and a substitute value only while a substitute usage is set.

        /// <summary>The extra fields in the order they are written (switches before the values they enable).</summary>
        public static readonly string[] AllHmiTagExtras =
        {
            "acquisitionMode", "acquisitionCycle", "persistent", "comment", "linearScaling",
            "plcStartValue", "plcEndValue", "hmiStartValue", "hmiEndValue", "initialValue",
            "minValue", "maxValue", "substituteValueUsage", "substituteValue"
        };

        private static readonly string[] ScalingValueExtras = { "plcStartValue", "plcEndValue", "hmiStartValue", "hmiEndValue" };

        // TIA Portal keeps these disabled on an internal tag (no connection): only a PLC-linked tag is acquired, scaled or substituted.
        private static readonly string[] ConnectedOnlyExtras = { "acquisitionMode", "acquisitionCycle", "linearScaling", "plcStartValue", "plcEndValue", "hmiStartValue", "hmiEndValue", "substituteValueUsage", "substituteValue" };

        internal static readonly JsonSerializerOptions HmiTagBackupJson = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>The extra fields a spec gives a value for (an empty value keeps the current one).</summary>
        private static List<(string Key, string Value)> SpecExtras(HmiTagSpec spec) =>
            AllHmiTagExtras
                .Select(key => (Key: key, Value: ExtraOf(spec, key)))
                .Where(e => !string.IsNullOrWhiteSpace(e.Value))
                .Select(e => (e.Key, e.Value!.Trim()))
                .ToList();

        private static string? ExtraOf(HmiTagSpec spec, string key) => key switch
        {
            "acquisitionMode" => spec.AcquisitionMode,
            "acquisitionCycle" => spec.AcquisitionCycle,
            "persistent" => spec.Persistent,
            "comment" => spec.Comment,
            "linearScaling" => spec.LinearScaling,
            "plcStartValue" => spec.PlcStartValue,
            "plcEndValue" => spec.PlcEndValue,
            "hmiStartValue" => spec.HmiStartValue,
            "hmiEndValue" => spec.HmiEndValue,
            "initialValue" => spec.InitialValue,
            "minValue" => spec.MinValue,
            "maxValue" => spec.MaxValue,
            "substituteValueUsage" => spec.SubstituteValueUsage,
            "substituteValue" => spec.SubstituteValue,
            _ => null
        };

        private static void SetExtraOf(HmiTagState state, string key, string? value)
        {
            switch (key)
            {
                case "acquisitionMode": state.AcquisitionMode = value; break;
                case "acquisitionCycle": state.AcquisitionCycle = value; break;
                case "persistent": state.Persistent = value; break;
                case "comment": state.Comment = value; break;
                case "linearScaling": state.LinearScaling = value; break;
                case "plcStartValue": state.PlcStartValue = value; break;
                case "plcEndValue": state.PlcEndValue = value; break;
                case "hmiStartValue": state.HmiStartValue = value; break;
                case "hmiEndValue": state.HmiEndValue = value; break;
                case "initialValue": state.InitialValue = value; break;
                case "minValue": state.MinValue = value; break;
                case "maxValue": state.MaxValue = value; break;
                case "substituteValueUsage": state.SubstituteValueUsage = value; break;
                case "substituteValue": state.SubstituteValue = value; break;
            }
        }

        /// <summary>Why the value cannot be written, or null when it can. Type-dependent values are checked when written.</summary>
        private static string? ValidateHmiTagExtra(string key, string value)
        {
            switch (key)
            {
                case "acquisitionMode":
                    return TryParseAcquisitionMode(value, out _) ? null
                        : $"acquisitionMode '{value}' is not one of {string.Join(", ", Enum.GetNames(typeof(HmiAcquisitionMode)))} (or 'Cyclic in operation', 'Cyclic continuous', 'On demand')";
                case "persistent":
                case "linearScaling":
                    return TryParseBool(value, out _) ? null : $"{key} '{value}' is not true/false";
                case "substituteValueUsage":
                    return Enum.TryParse<HmiSubstituteValueUsage>(value, true, out var usage) && Enum.IsDefined(typeof(HmiSubstituteValueUsage), usage) ? null
                        : $"substituteValueUsage '{value}' is not one of {string.Join(", ", Enum.GetNames(typeof(HmiSubstituteValueUsage)))}";
                case "minValue":
                case "maxValue":
                    return IsNone(value) || IsNumber(value) ? null : $"{key} '{value}' is not a number or 'none'";
                case "plcStartValue":
                case "plcEndValue":
                case "hmiStartValue":
                case "hmiEndValue":
                    return IsNumber(value) ? null : $"{key} '{value}' is not a number";
                case "acquisitionCycle":
                    return value.StartsWith("T", StringComparison.OrdinalIgnoreCase) ? null : $"acquisitionCycle '{value}' is not a cycle name such as 'T1s', 'T500ms' or 'T100ms'";
                default:
                    return null;
            }
        }

        /// <summary>Reads one extra field as text, in the form the tools take it back.</summary>
        private static string? ReadHmiTagExtra(HmiTag tag, string key, string? commentLanguage)
        {
            switch (key)
            {
                case "acquisitionMode": return tag.AcquisitionMode.ToString();
                case "acquisitionCycle": return tag.AcquisitionCycle;
                case "persistent": return tag.Persistent ? "true" : "false";
                case "comment": return PlainComment(CommentTarget(tag, commentLanguage)?.Text);
                case "linearScaling": return tag.LinearScaling ? "true" : "false";
                case "plcStartValue": return TagValueText(tag.PlcStartValue);
                case "plcEndValue": return TagValueText(tag.PlcEndValue);
                case "hmiStartValue": return TagValueText(tag.HmiStartValue);
                case "hmiEndValue": return TagValueText(tag.HmiEndValue);
                case "initialValue": return TagValueText(tag.InitialValue);
                case "minValue": return RangeText(tag.InitialMinValue);
                case "maxValue": return RangeText(tag.InitialMaxValue);
                case "substituteValueUsage": return tag.SubstituteValue?.SubstituteValueUsage.ToString();
                case "substituteValue": return TagValueText(tag.SubstituteValue?.Value);
                default: return null;
            }
        }

        /// <summary>
        /// Writes the extra fields of a spec to a tag, skipping values equal to the current ones and
        /// values TIA Portal keeps disabled; each skip with a reason goes to 'notes'.
        /// Returns the keys that were written.
        /// </summary>
        private static List<string> ApplyHmiTagExtras(HmiTag tag, HmiTagSpec spec, List<string> notes)
        {
            var written = new List<string>();
            var extras = SpecExtras(spec);
            if (extras.Count == 0)
            {
                return written;
            }

            if (tag.TagType != HmiTagType.Simple)
            {
                notes.Add($"'{tag.Name}': is a {tag.TagType} tag; its properties ({string.Join(", ", extras.Select(e => e.Key))}) are set on its members in TIA Portal, not here");
                return written;
            }

            foreach (var (key, value) in extras)
            {
                var current = ReadHmiTagExtra(tag, key, spec.CommentLanguage);
                if (SameHmiTagExtra(key, current, value))
                {
                    continue;
                }

                if (ConnectedOnlyExtras.Contains(key) && IsInternalHmiTag(tag))
                {
                    notes.Add($"'{tag.Name}': {key} not set, an internal tag (no connection) has no {key} in TIA Portal");
                    continue;
                }

                if (ScalingValueExtras.Contains(key) && !tag.LinearScaling)
                {
                    notes.Add($"'{tag.Name}': {key} not set, linear scaling is off (give linearScaling true with it)");
                    continue;
                }

                if (key == "substituteValue" && tag.SubstituteValue?.SubstituteValueUsage == HmiSubstituteValueUsage.None)
                {
                    notes.Add($"'{tag.Name}': substituteValue not set, substituteValueUsage is None (give a usage with it, e.g. InvalidValue)");
                    continue;
                }

                WriteHmiTagExtra(tag, key, value, spec.CommentLanguage);
                written.Add(key);
            }

            return written;
        }

        private static void WriteHmiTagExtra(HmiTag tag, string key, string value, string? commentLanguage)
        {
            switch (key)
            {
                case "acquisitionMode": tag.AcquisitionMode = ParseAcquisitionMode(value); break;
                case "acquisitionCycle": tag.AcquisitionCycle = value; break;
                case "persistent": tag.Persistent = ParseBool(value); break;
                case "linearScaling": tag.LinearScaling = ParseBool(value); break;
                case "comment":
                    var item = CommentTarget(tag, commentLanguage)
                        ?? throw new PortalException(PortalErrorCode.InvalidParams,
                            string.IsNullOrWhiteSpace(commentLanguage)
                                ? $"'{tag.Name}': the tag comment has no project language to write to"
                                : $"'{tag.Name}': the project has no comment language '{commentLanguage}'");
                    item.Text = value;
                    break;
                case "plcStartValue":
                case "plcEndValue":
                    SetTypedAttribute(tag, Capitalize(key), value, tag.DataType, tag.Name);
                    break;
                case "hmiStartValue":
                case "hmiEndValue":
                case "initialValue":
                    SetTypedAttribute(tag, Capitalize(key), value, tag.HmiDataType, tag.Name);
                    break;
                case "minValue":
                case "maxValue":
                    HmiRange range = key == "minValue" ? tag.InitialMinValue : tag.InitialMaxValue;
                    if (IsNone(value))
                    {
                        range.ValueType = HmiLimitValueType.None;
                    }
                    else
                    {
                        if (range.ValueType != HmiLimitValueType.Constant) range.ValueType = HmiLimitValueType.Constant;
                        SetTypedAttribute(range, "Value", value, tag.HmiDataType, tag.Name);
                    }
                    break;
                case "substituteValueUsage":
                    tag.SubstituteValue.SubstituteValueUsage = (HmiSubstituteValueUsage)Enum.Parse(typeof(HmiSubstituteValueUsage), value, true);
                    break;
                case "substituteValue":
                    SetTypedAttribute(tag.SubstituteValue, "Value", value, tag.HmiDataType, tag.Name);
                    break;
            }
        }

        private static bool SameHmiTagExtra(string key, string? current, string wanted)
        {
            current ??= string.Empty;
            switch (key)
            {
                case "persistent":
                case "linearScaling":
                    return TryParseBool(current, out var a) && TryParseBool(wanted, out var b) && a == b;
                case "acquisitionMode":
                    return TryParseAcquisitionMode(current, out var x) && TryParseAcquisitionMode(wanted, out var y) && x == y;
                case "acquisitionCycle":
                case "substituteValueUsage":
                    return string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase);
                case "minValue":
                case "maxValue":
                    if (IsNone(current) || IsNone(wanted)) return IsNone(current) && IsNone(wanted);
                    return SameNumber(current, wanted);
                case "comment":
                    return string.Equals(current, wanted, StringComparison.Ordinal);
                default:
                    return SameNumber(current, wanted) || string.Equals(current, wanted, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Sets a value attribute (start/end values, initial value, range, substitute value) whose
        /// Openness type depends on the tag's data type: the supported type matching 'dataType' is
        /// tried first, then the other supported types the text converts to.
        /// </summary>
        private static void SetTypedAttribute(IEngineeringObject target, string attribute, string text, string? dataType, string tagName)
        {
            var info = target.GetAttributeInfos().FirstOrDefault(a => a.Name == attribute);
            var supported = (info?.SupportedTypes ?? Enumerable.Empty<Type>())
                .Select(t => Nullable.GetUnderlyingType(t) ?? t)
                .Distinct()
                .ToList();

            var preferred = ClrTypeOfHmiDataType(dataType);
            var candidates = new List<Type>();
            if (preferred != null && (supported.Count == 0 || supported.Contains(preferred))) candidates.Add(preferred);

            // Without a matching type: numbers before text; dates and durations only when asked for.
            candidates.AddRange(supported
                .Where(t => t != preferred && t != typeof(DateTime) && t != typeof(TimeSpan))
                .OrderBy(t => t == typeof(string) ? 2 : t == typeof(double) ? 0 : 1));

            foreach (var type in candidates)
            {
                if (TryConvertText(text, type, out var value))
                {
                    target.SetAttribute(attribute, value);
                    return;
                }
            }

            throw new PortalException(PortalErrorCode.InvalidParams,
                $"'{tagName}': '{text}' is not a valid {attribute} for data type '{dataType}'.");
        }

        private static Type? ClrTypeOfHmiDataType(string? dataType)
        {
            switch ((dataType ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "bool": return typeof(bool);
                case "sint": return typeof(sbyte);
                case "int": return typeof(short);
                case "dint": return typeof(int);
                case "lint": return typeof(long);
                case "usint": case "byte": return typeof(byte);
                case "uint": case "word": return typeof(ushort);
                case "udint": case "dword": return typeof(uint);
                case "ulint": case "lword": return typeof(ulong);
                case "real": return typeof(float);
                case "lreal": return typeof(double);
                case "string": case "wstring": case "char": case "wchar": return typeof(string);
                case "datetime": case "date_and_time": case "dtl": case "ldt": return typeof(DateTime);
                case "time": case "ltime": return typeof(TimeSpan);
                default: return null;
            }
        }

        private static bool TryConvertText(string text, Type type, out object? value)
        {
            value = null;
            var trimmed = text.Trim();
            try
            {
                if (type == typeof(string)) { value = text; return true; }
                if (type == typeof(bool)) { var ok = TryParseBool(trimmed, out var b); value = b; return ok; }
                if (type == typeof(DateTime)) { var ok = DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d); value = d; return ok; }
                if (type == typeof(TimeSpan)) { var ok = TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out var s); value = s; return ok; }
                if (type.IsEnum) return false;

                value = Convert.ChangeType(trimmed, type, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException)
            {
                return false;
            }
        }

        private static global::Siemens.Engineering.MultilingualTextItem? CommentTarget(HmiTag tag, string? culture)
        {
            var items = tag.Comment?.Items;
            if (items == null || items.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(culture))
            {
                return CommentItem(tag, culture!.Trim());
            }

            return items.FirstOrDefault(i => string.Equals(i.Language?.Culture?.Name, "en-US", StringComparison.OrdinalIgnoreCase)) ?? items.First();
        }

        private static string RangeText(HmiRange? range)
        {
            if (range == null || range.ValueType == HmiLimitValueType.None) return "none";
            if (range.ValueType == HmiLimitValueType.Tag) return "tag:" + TagValueText(range.Value);
            return TagValueText(range.Value);
        }

        private static string TagValueText(object? value) => value switch
        {
            null => string.Empty,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };

        private static bool IsNone(string value) => value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);

        private static bool IsNumber(string value) =>
            double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        private static bool SameNumber(string a, string b) =>
            double.TryParse(a.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            && double.TryParse(b.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            && x.Equals(y);

        private static string Capitalize(string key) => char.ToUpperInvariant(key[0]) + key.Substring(1);

        /// <summary>
        /// Sets the data type unless it already has it. A tag linked symbolically to a PLC tag
        /// takes its type from the PLC tag and TIA Portal refuses the write, so a different type
        /// for such a tag is reported in 'notes' instead of failing the call.
        /// </summary>
        private static bool SetHmiTagDataType(HmiTag tag, string? dataType, List<string> notes)
        {
            if (string.IsNullOrWhiteSpace(dataType) || string.Equals(tag.DataType, dataType!.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!IsInternalHmiTag(tag) && !string.IsNullOrEmpty(tag.PlcTag) && tag.AccessMode == HmiAccessMode.SymbolicAccess)
            {
                notes.Add($"'{tag.Name}': dataType '{dataType.Trim()}' not set, a symbolically linked tag takes its type from the PLC tag ('{tag.DataType}')");
                return false;
            }

            tag.DataType = dataType.Trim();
            return true;
        }
    }
}
