using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;

namespace iNTERFACEWARE.Chameleon
{
    /// <summary>
    /// Converts a Mac-Lab ORU^R01 (HL7 2.3) message into the XML that Chameleon produced with
    /// HL7ToXMLMacLab.vmd, i.e. what Medcon's HemodynamicMacLabConvertor.PostProcessResult reads:
    ///
    ///   Chameleon_Import/ORUR01/PatientData/PatientData.*
    ///   Chameleon_Import/ORUR01/ORUR01.ObservetionGroup            (sic) one per OBR
    ///       ObservationGroup/ObservationGroup.*                     OBR fields
    ///       Observation/Observation.*                               one per OBX
    ///
    /// Field names and order come from the .vmd. Like Chameleon, EMPTY FIELDS ARE OMITTED. Medcon depends on
    /// this: an OBR group becomes a HemodataCondition only when ObservationGroup.DataGroupID (OBR-4.1) exists.
    /// MSH/PV1/ORC and unknown segments are skipped (PostProcessResult never reads them).
    /// See docs/DESIGN.md.
    /// </summary>
    public static class Hl7ToChameleonXml
    {
        private sealed class F
        {
            internal readonly string Name;
            internal readonly int Field;      // HL7 field number (MSH-style numbering not needed: only PID/OBR/OBX)
            internal readonly int Component;  // 1-based
            internal readonly bool IsTimestamp;

            internal F(string name, int field, int component = 1, bool ts = false)
            {
                Name = name; Field = field; Component = component; IsTimestamp = ts;
            }
        }

        // PID (HL7 2.3), VMD order
        private static readonly F[] Pid =
        {
            new F("PID_SetID", 1),
            new F("PatientExternalID1", 2, 1), new F("PatientExternalID2", 2, 2), new F("PatientExternalID3", 2, 3),
            new F("PatientInternalID1", 3, 1), new F("PatientInternalID2", 3, 2), new F("PatientInternalID3", 3, 3),
            new F("AlternatePatientID", 4),
            new F("PatientFamilyName", 5, 1), new F("PatientGivenName", 5, 2), new F("PatientMiddleName", 5, 3),
            new F("MothersMaidenFamilyNameName", 6, 1), new F("MothersMaidenGivenNameName", 6, 2), new F("MothersMaidenMiddleName", 6, 3),
            new F("DateTimeofBirth", 7, 1, ts: true),
            new F("Sex", 8),
            new F("PatientAliasFamilyName", 9, 1), new F("PatientAliasGivenName", 9, 2), new F("PatientAliasMiddleName", 9, 3),
            new F("PatientAddressStreet", 11, 1), new F("PatientAddressSecondLine", 11, 2), new F("PatientAddressCity", 11, 3),
            new F("PatientAddressStateorProvince", 11, 4), new F("PatientAddressZipOrPostalCode", 11, 5), new F("PatientAddressCountry", 11, 6),
            new F("PhoneHomeNumber", 13), new F("PhoneBusinessNumber", 14),
            new F("PrimaryLanguageID", 15, 1), new F("PrimaryLanguageText", 15, 2),
            new F("PatientAccountNumberID", 18),
            new F("PatientSSNNumber", 19),
            new F("DriversLicenceNumber", 20, 1), new F("DriversLicenceIssuingProvinceCountry", 20, 2), new F("DriversLicenceExpirationDate", 20, 3),
            new F("EthnicGroup", 22),
            new F("BirthPlace", 23),
            new F("Citizenship", 26),
            new F("NationaltyID", 28, 1), new F("NationaltyText", 28, 2),
            new F("PatientDeathDateAndTime", 29, 1, ts: true),
            new F("CountyCode", 12),
            new F("Race", 10),
            new F("MaritalStatus", 16),
            new F("Religion", 17),
        };

        // OBR (HL7 2.3), VMD order
        private static readonly F[] Obr = BuildObr();

        private static F[] BuildObr()
        {
            var list = new List<F>
            {
                new F("IndexOfOBR", 1),
                new F("FillerOrderID", 3),
                new F("DataGroupID", 4, 1),
                new F("DataGroupDescription", 4, 2),
                new F("DateTime", 7, 1, ts: true),
                new F("EndDateTime", 8, 1, ts: true),
                new F("Placer", 18),
                new F("DiagnosticServSectID", 24),
                new F("ResultStatus", 25),
                new F("PrincipalResultInterpreterField", 32, 1),
            };
            for (int i = 2; i <= 15; i++)
            {
                list.Add(new F("PrincipalResultInterpreterField" + i, 32, i));
            }
            return list.ToArray();
        }

        // OBX (HL7 2.3), VMD order
        private static readonly F[] Obx = BuildObx();

        private static F[] BuildObx()
        {
            var list = new List<F>
            {
                new F("SetIDOBX", 1),
                new F("ValueType", 2),
                new F("IdentifierCode", 3, 1),
                new F("IdentifierDescription", 3, 2),
                new F("SubID", 4),
            };
            for (int i = 1; i <= 16; i++)
            {
                list.Add(new F("ValueField" + i, 5, i));
            }
            list.Add(new F("UnitsIdentifier", 6));
            list.Add(new F("ReferencesRange", 7));
            list.Add(new F("AbnormalFlags", 8));
            list.Add(new F("Probability", 9));
            list.Add(new F("NatureofAbnormalTest", 10));
            list.Add(new F("ObservResultStatus", 11));
            list.Add(new F("DateLastObsNormalValues", 12, 1, ts: true));
            list.Add(new F("UserDefinedAccessChecks", 13));
            list.Add(new F("DateTimeoftheObservation", 14, 1, ts: true));
            list.Add(new F("ProducersIDIdentifier", 15));
            list.Add(new F("ResponsibleObserverIDNumber", 16));
            list.Add(new F("ObservationMethodIdentifier", 17));
            return list.ToArray();
        }

        /// <summary>
        /// OBX-3.1 identifier codes that newer Mac-Lab versions spell differently from what Medcon's MacLab maps expect.
        /// Mac-Lab 6.8 sends "HemoMeas_Mean_Pressure"; SchemaMacLab / TransformMacLabToIntermediate expect
        /// "HemoMeas_MeanPressure". Without this, mean-only sites (VEN, RA, ...) are silently dropped.
        /// </summary>
        private static readonly Dictionary<string, string> IdentifierCodeAliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "HemoMeas_Mean_Pressure", "HemoMeas_MeanPressure" },
        };

        private sealed class Delims
        {
            internal char Field = '|', Component = '^', Repetition = '~', Escape = '\\', SubComponent = '&';
        }

        public static string Convert(string hl7)
        {
            if (string.IsNullOrEmpty(hl7))
            {
                throw new ChameleonException("Empty message.", 0);
            }

            string[] segments = hl7.Replace("\r\n", "\r").Replace('\n', '\r').Split(new[] { '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || !segments[0].StartsWith("MSH", StringComparison.Ordinal) || segments[0].Length < 8)
            {
                throw new ChameleonException("Message does not start with a valid MSH segment.", 0);
            }

            var d = new Delims
            {
                Field = segments[0][3],
                Component = segments[0][4],
                Repetition = segments[0][5],
                Escape = segments[0][6],
                SubComponent = segments[0][7],
            };

            var sb = new StringBuilder();
            var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true, Encoding = Encoding.UTF8 };
            using (var sw = new StringWriter(sb))
            using (var w = XmlWriter.Create(sw, settings))
            {
                w.WriteStartElement("Chameleon_Import");
                w.WriteStartElement("ORUR01");

                bool pidWritten = false;
                bool groupOpen = false;

                foreach (string seg in segments)
                {
                    string id = seg.Length >= 3 ? seg.Substring(0, 3) : seg;
                    string[] fields = seg.Split(d.Field); // fields[n] == HL7 field n for non-MSH segments

                    switch (id)
                    {
                        case "PID":
                            if (!pidWritten)
                            {
                                WriteFields(w, "PatientData", "PatientData.", Pid, fields, d);
                                pidWritten = true;
                            }
                            break;

                        case "OBR":
                            if (groupOpen)
                            {
                                w.WriteEndElement(); // ORUR01.ObservetionGroup
                            }
                            w.WriteStartElement("ORUR01.ObservetionGroup");
                            groupOpen = true;
                            WriteFields(w, "ObservationGroup", "ObservationGroup.", Obr, fields, d);
                            break;

                        case "OBX":
                            if (!groupOpen)
                            {
                                // OBX before any OBR: Chameleon's grammar would reject; keep data in an anonymous group
                                w.WriteStartElement("ORUR01.ObservetionGroup");
                                w.WriteStartElement("ObservationGroup");
                                w.WriteEndElement();
                                groupOpen = true;
                            }
                            WriteFields(w, "Observation", "Observation.", Obx, fields, d);
                            break;

                        default:
                            // MSH, PV1, ORC, NTE, ... not consumed by Medcon's PostProcessResult
                            break;
                    }
                }

                if (groupOpen)
                {
                    w.WriteEndElement();
                }
                if (!pidWritten)
                {
                    // PostProcessResult throws if PatientData is missing; emit an empty one and let Medcon report it later
                    w.WriteStartElement("PatientData");
                    w.WriteEndElement();
                }

                w.WriteEndElement(); // ORUR01
                w.WriteEndElement(); // Chameleon_Import
            }
            return sb.ToString();
        }

        private static void WriteFields(XmlWriter w, string element, string prefix, F[] map, string[] fields, Delims d)
        {
            w.WriteStartElement(element);
            foreach (F f in map)
            {
                string v = Get(fields, f.Field, f.Component, d);
                if (f.IsTimestamp && v.Length > 0 && !IsHl7Timestamp(v))
                {
                    v = string.Empty; // e.g. Mac-Lab sends DOB "  -1-1-1" when unknown
                }
                if (ReferenceEquals(map, Obx) && f.Name == "IdentifierCode" && IdentifierCodeAliases.TryGetValue(v, out string alias))
                {
                    v = alias;
                }
                if (v.Length > 0)
                {
                    w.WriteElementString(prefix + f.Name, v);
                }
            }
            w.WriteEndElement();
        }

        private static string Get(string[] fields, int field, int component, Delims d)
        {
            if (field >= fields.Length)
            {
                return string.Empty;
            }
            string value = fields[field];
            int rep = value.IndexOf(d.Repetition);
            if (rep >= 0)
            {
                value = value.Substring(0, rep); // first repetition only
            }
            string[] comps = value.Split(d.Component);
            if (component - 1 >= comps.Length)
            {
                return string.Empty;
            }
            string c = comps[component - 1];
            int sub = c.IndexOf(d.SubComponent);
            if (sub >= 0)
            {
                c = c.Substring(0, sub); // first sub-component only
            }
            return Unescape(c, d);
        }

        private static string Unescape(string s, Delims d)
        {
            if (s.IndexOf(d.Escape) < 0)
            {
                return s;
            }
            var sb = new StringBuilder(s.Length);
            int i = 0;
            while (i < s.Length)
            {
                char ch = s[i];
                if (ch == d.Escape)
                {
                    int end = s.IndexOf(d.Escape, i + 1);
                    if (end > i)
                    {
                        string code = s.Substring(i + 1, end - i - 1);
                        switch (code)
                        {
                            case "F": sb.Append(d.Field); break;
                            case "S": sb.Append(d.Component); break;
                            case "T": sb.Append(d.SubComponent); break;
                            case "R": sb.Append(d.Repetition); break;
                            case "E": sb.Append(d.Escape); break;
                            case ".br": sb.Append("\r\n"); break;
                            default:
                                if (code.Length > 1 && code[0] == 'X' && TryHex(code.Substring(1), sb))
                                {
                                    break;
                                }
                                sb.Append(s, i, end - i + 1); // unknown escape: keep literally
                                break;
                        }
                        i = end + 1;
                        continue;
                    }
                }
                sb.Append(ch);
                i++;
            }
            return sb.ToString();
        }

        private static bool TryHex(string hex, StringBuilder sb)
        {
            if (hex.Length % 2 != 0)
            {
                return false;
            }
            for (int k = 0; k < hex.Length; k += 2)
            {
                if (!byte.TryParse(hex.Substring(k, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
                {
                    return false;
                }
                sb.Append((char)b);
            }
            return true;
        }

        // YYYY[MM[DD[HH[MM[SS[.S[S[S[S]]]]]]]]][+/-ZZZZ]
        private static bool IsHl7Timestamp(string v)
        {
            int i = 0;
            int digits = 0;
            while (i < v.Length && char.IsDigit(v[i])) { i++; digits++; }
            if (digits < 4 || digits > 14 || digits % 2 != 0)
            {
                return false;
            }
            if (i < v.Length && v[i] == '.')
            {
                i++;
                int frac = 0;
                while (i < v.Length && char.IsDigit(v[i])) { i++; frac++; }
                if (frac == 0 || frac > 4) return false;
            }
            if (i < v.Length && (v[i] == '+' || v[i] == '-'))
            {
                i++;
                int tz = 0;
                while (i < v.Length && char.IsDigit(v[i])) { i++; tz++; }
                if (tz != 4) return false;
            }
            return i == v.Length;
        }
    }
}
