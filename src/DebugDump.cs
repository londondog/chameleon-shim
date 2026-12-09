using System;
using System.IO;
using System.Text;

namespace iNTERFACEWARE.Chameleon
{
    /// <summary>
    /// Optional diagnostics. If a folder named "ChmShimDump" exists next to CHM_CSHARP.dll, every conversion
    /// writes &lt;timestamp&gt;_in.hl7 and &lt;timestamp&gt;_out.xml there. Create the folder to switch on, delete it to switch off.
    /// Never throws.
    /// </summary>
    internal static class DebugDump
    {
        internal static void Write(string stamp, string vmdPath, string hl7, string xml)
        {
            try
            {
                string dir = Path.Combine(Path.GetDirectoryName(typeof(DebugDump).Assembly.Location) ?? ".", "ChmShimDump");
                if (!Directory.Exists(dir))
                {
                    return;
                }
                File.WriteAllText(Path.Combine(dir, stamp + "_in.hl7"), hl7 ?? string.Empty, Encoding.UTF8);
                if (xml != null) // null when the conversion failed: keep the input for the post-mortem
                {
                    File.WriteAllText(Path.Combine(dir, stamp + "_out.xml"), "<!-- vmd: " + vmdPath + " -->\r\n" + xml, Encoding.UTF8);
                }
            }
            catch
            {
                // diagnostics must never break the import
            }
        }
    }
}
