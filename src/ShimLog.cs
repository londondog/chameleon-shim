using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace iNTERFACEWARE.Chameleon
{
    /// <summary>
    /// Readable per-message log, because the Interface Server tracker only says "Chameleon conversion passed".
    /// Switch on by creating a folder named "ChmShimLog" next to CHM_CSHARP.dll; delete it to switch off.
    /// Appends to ChmShimLog\hemolink_yyyyMMdd.log, one block per message:
    ///   - message header (MSH-3/4/9/10/12), segment counts, OBR groups and hemo conditions with OBX counts
    ///   - OBX types and groups that Transform\SchemaMacLab.xml doesn't know: Medcon's ValidateContent deletes
    ///     those WITHOUT any warning in the tracker, so this is the only place they show up
    ///   - renamed identifiers (aliases), invalid timestamps dropped, "no value" sentinels
    ///   - result (ok / error) and the dump id (same stamp as ChmShimDump files, if that's on too)
    /// No patient identifiers are written (no PID values). Never throws.
    /// </summary>
    internal static class ShimLog
    {
        private static readonly object Gate = new object();

        internal static string Folder()
        {
            string dir = Path.Combine(Path.GetDirectoryName(typeof(ShimLog).Assembly.Location) ?? ".", "ChmShimLog");
            return Directory.Exists(dir) ? dir : null;
        }

        internal static void Write(string stamp, string vmdPath, string hl7, string xml, Exception error, long elapsedMs)
        {
            try
            {
                string dir = Folder();
                if (dir == null)
                {
                    return;
                }
                string text = Describe(stamp, vmdPath, hl7, xml, error, elapsedMs);
                string file = Path.Combine(dir, "hemolink_" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                lock (Gate)
                {
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        try
                        {
                            using (var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                            using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                            {
                                sw.Write(text);
                            }
                            break;
                        }
                        catch (IOException)
                        {
                            Thread.Sleep(50);
                        }
                    }
                }
            }
            catch
            {
                // diagnostics must never break the import
            }
        }

        internal static string Describe(string stamp, string vmdPath, string hl7, string xml, Exception error, long elapsedMs)
        {
            var sb = new StringBuilder();
            var warn = new List<string>();
            var info = new List<string>();

            string[] segs = (hl7 ?? string.Empty).Replace("\r\n", "\r").Replace('\n', '\r')
                .Split(new[] { '\r' }, StringSplitOptions.RemoveEmptyEntries);
            char fs = '|', cs = '^';
            string[] msh = new string[0];
            if (segs.Length > 0 && segs[0].StartsWith("MSH", StringComparison.Ordinal) && segs[0].Length > 4)
            {
                fs = segs[0][3];
                cs = segs[0][4];
                msh = segs[0].Split(fs);
            }
            string M(int n) => n - 1 < msh.Length && n >= 1 ? msh[n - 1] : string.Empty; // MSH-1 is the separator itself

            sb.AppendLine();
            sb.AppendFormat("==== {0:yyyy-MM-dd HH:mm:ss.fff}  dump id {1}  pid {2}\r\n", DateTime.Now, stamp, Process.GetCurrentProcess().Id);
            sb.AppendFormat("message  {0} / {1}  type {2}  control id {3}  HL7 {4}\r\n",
                M(3), M(4), M(9).Replace(cs, '^'), M(10), M(12));

            var segCount = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var groups = new List<string[]>(); // [label, schemaGroup or null for conditions, obxCount]
            var obxTypes = new Dictionary<string, int>(StringComparer.Ordinal);
            var typeGroup = new Dictionary<string, string>(StringComparer.Ordinal);
            int sentinel = 0, stars = 0, aliased = 0;
            bool pv1 = false, badDob = false;
            string currentGroup = "(before first OBR)";
            int currentIdx = -1;

            foreach (string seg in segs)
            {
                string id = seg.Length >= 3 ? seg.Substring(0, 3) : seg;
                segCount[id] = segCount.TryGetValue(id, out int c) ? c + 1 : 1;
                string[] f = seg.Split(fs);
                switch (id)
                {
                    case "PV1":
                        pv1 = true;
                        break;
                    case "PID":
                        string dob = f.Length > 7 ? f[7].Split(cs)[0] : string.Empty;
                        if (dob.Trim().Length > 0 && !dob.Trim().All(char.IsDigit))
                        {
                            badDob = true;
                        }
                        break;
                    case "OBR":
                        string[] o4 = f.Length > 4 ? f[4].Split(cs) : new[] { string.Empty };
                        string gid = o4[0].Trim();
                        string gname = o4.Length > 1 ? o4[1].Trim() : string.Empty;
                        bool isCondition = gid.Length > 0 && gid != "-1" && int.TryParse(gid, out _);
                        currentGroup = isCondition ? "condition " + gid + " '" + (gname.Length > 0 ? gname : "Unknown") + "'" : gname;
                        groups.Add(new[] { currentGroup, isCondition ? null : "ObservationGroup." + gname.Replace(" ", "_x0020_"), "0" });
                        currentIdx = groups.Count - 1;
                        break;
                    case "OBX":
                        string code = f.Length > 3 ? f[3].Split(cs)[0] : string.Empty;
                        if (code == "HemoMeas_Mean_Pressure")
                        {
                            aliased++;
                            code = "HemoMeas_MeanPressure";
                        }
                        obxTypes[code] = obxTypes.TryGetValue(code, out int n) ? n + 1 : 1;
                        if (!typeGroup.ContainsKey(code))
                        {
                            typeGroup[code] = currentGroup;
                        }
                        if (currentIdx >= 0)
                        {
                            groups[currentIdx][2] = (int.Parse(groups[currentIdx][2]) + 1).ToString();
                        }
                        if (f.Length > 5)
                        {
                            foreach (string comp in f[5].Split(cs))
                            {
                                string t = comp.Trim();
                                if (t == "32767") sentinel++;
                                else if (t == "***") stars++;
                            }
                        }
                        break;
                }
            }

            sb.Append("segments ").AppendLine(string.Join(", ", segCount.Select(kv => kv.Key + " " + kv.Value)));
            sb.Append("groups   ").AppendLine(string.Join(", ", groups.Select(g => g[0] + " (" + g[2] + ")")));
            sb.Append("OBX types ").AppendLine(string.Join(", ", obxTypes.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + " " + kv.Value)));

            // What the SchemaMacLab filter will remove (Medcon: ModalityBase.ValidateContent, silent)
            HashSet<string> known = SchemaNames(vmdPath);
            if (known == null)
            {
                info.Add("SchemaMacLab.xml not found next to the .vmd (..\\Transform\\SchemaMacLab.xml); schema check skipped");
            }
            else
            {
                foreach (var kv in obxTypes.OrderBy(k => k.Key))
                {
                    if (!known.Contains("Observation." + kv.Key))
                    {
                        warn.Add($"OBX type '{kv.Key}' x{kv.Value} (in {typeGroup[kv.Key]}) is not in SchemaMacLab.xml -> removed by the schema filter, no tracker warning");
                    }
                }
                foreach (var g in groups.Where(g => g[1] != null).GroupBy(g => g[1]))
                {
                    if (!known.Contains(g.Key))
                    {
                        warn.Add($"OBR group '{g.First()[0]}' x{g.Count()} is not in SchemaMacLab.xml -> whole group removed");
                    }
                }
            }

            var conditionNames = groups.Where(g => g[1] == null).Select(g => g[0].Substring(g[0].IndexOf('\'') )).ToList();
            foreach (var dup in conditionNames.GroupBy(x => x).Where(x => x.Count() > 1))
            {
                info.Add($"{dup.Count()} conditions named {dup.Key}: Medcon merges them into one (UniteSameHemoCondition)");
            }
            if (aliased > 0) info.Add($"renamed HemoMeas_Mean_Pressure -> HemoMeas_MeanPressure x{aliased} (Mac-Lab 6.8 spelling)");
            if (badDob) warn.Add("PID-7 date of birth is not a valid HL7 timestamp -> sent as empty");
            if (!pv1) info.Add("no PV1 segment: no visit/accession, so Medcon matches the procedure by patient id + time window only");
            if (sentinel > 0) info.Add($"{sentinel} component(s) = 32767 (Mac-Lab 'no value')");
            if (stars > 0) info.Add($"{stars} component(s) = *** (Mac-Lab 'not measured')");

            foreach (string w in warn) sb.Append("WARN  ").AppendLine(w);
            foreach (string i in info) sb.Append("info  ").AppendLine(i);

            if (error != null)
            {
                sb.Append("RESULT ERROR  ").AppendLine(error.GetType().Name + ": " + error.Message);
            }
            else
            {
                sb.AppendFormat("RESULT ok  {0:N0} chars of XML in {1} ms ({2} warning(s))\r\n", xml?.Length ?? 0, elapsedMs, warn.Count);
            }
            return sb.ToString();
        }

        private static readonly Dictionary<string, HashSet<string>> SchemaCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>ElementType names in ..\Transform\SchemaMacLab.xml (relative to the .vmd), cached per path + timestamp.</summary>
        private static HashSet<string> SchemaNames(string vmdPath)
        {
            try
            {
                string pre = Path.GetDirectoryName(vmdPath);
                string schema = Path.Combine(Path.GetDirectoryName(pre) ?? ".", "Transform", "SchemaMacLab.xml");
                if (!File.Exists(schema))
                {
                    return null;
                }
                string key = schema + "|" + File.GetLastWriteTimeUtc(schema).Ticks;
                lock (SchemaCache)
                {
                    if (SchemaCache.TryGetValue(key, out var cached))
                    {
                        return cached;
                    }
                    var doc = new XmlDocument();
                    doc.Load(schema);
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (XmlNode n in doc.SelectNodes("//*[local-name()='ElementType']/@name"))
                    {
                        names.Add(n.Value);
                    }
                    SchemaCache[key] = names;
                    return names;
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
