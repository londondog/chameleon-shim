using System;
using System.IO;

namespace iNTERFACEWARE.Chameleon
{
    /// <summary>
    /// Replacement for Chameleon's Engine. Medcon (InterfaceServer.Runtime, HL7Wrapper.ConvertHL72XML) only does:
    ///   using (var e = new DynamicEngine()) { e.Load(vmdPath); xml = e.TranslateMessageToXml(hl7); }
    /// so only those members are real. Everything else in the original API is deliberately absent.
    /// </summary>
    public class Engine : IDisposable
    {
        private string m_vmdPath;
        private bool m_disposed;

        public Engine()
        {
        }

        /// <summary>
        /// Original: loads a Chameleon .vmd message definition. We don't interpret the .vmd; the
        /// message grammar is built in (Hl7ToChameleonXml). The path is checked and kept for logging.
        /// </summary>
        public void Load(string mappingFile)
        {
            ThrowIfDisposed();
            if (string.IsNullOrEmpty(mappingFile) || !File.Exists(mappingFile))
            {
                throw new ChameleonException("Could not open VMD file '" + mappingFile + "'.", 0);
            }
            m_vmdPath = mappingFile;
        }

        /// <summary>
        /// Original: CHMengineTranslateMessageToHl7StandardXml. Returns the Chameleon_Import XML that
        /// Medcon's HemodynamicMacLabConvertor.PostProcessResult reads.
        /// </summary>
        public string TranslateMessageToXml(string flatwire)
        {
            ThrowIfDisposed();
            if (m_vmdPath == null)
            {
                throw new ChameleonException("No VMD file loaded.", 0);
            }
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string xml;
            try
            {
                xml = Hl7ToChameleonXml.Convert(flatwire);
            }
            catch (ChameleonException ex)
            {
                ShimLog.Write(stamp, m_vmdPath, flatwire, null, ex, sw.ElapsedMilliseconds);
                DebugDump.Write(stamp, m_vmdPath, flatwire, null);
                throw;
            }
            catch (Exception ex)
            {
                ShimLog.Write(stamp, m_vmdPath, flatwire, null, ex, sw.ElapsedMilliseconds);
                DebugDump.Write(stamp, m_vmdPath, flatwire, null);
                throw new ChameleonException("CHM_CSHARP replacement failed to parse message: " + ex.Message, 0);
            }
            ShimLog.Write(stamp, m_vmdPath, flatwire, xml, null, sw.ElapsedMilliseconds);
            DebugDump.Write(stamp, m_vmdPath, flatwire, xml);
            return xml;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            m_disposed = true;
        }

        private void ThrowIfDisposed()
        {
            if (m_disposed)
            {
                throw new ObjectDisposedException(GetType().Name);
            }
        }
    }

    /// <summary>Medcon instantiates DynamicEngine; all behaviour is in Engine.</summary>
    public class DynamicEngine : Engine
    {
    }
}
