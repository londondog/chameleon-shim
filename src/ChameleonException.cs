using System;

namespace iNTERFACEWARE.Chameleon
{
    /// <summary>
    /// Same type/namespace as the original so Medcon's HL7Wrapper `catch (ChameleonException)` still matches.
    /// Only Message is used by Medcon (HL7Wrapper.GetChameleonExceptionMessage).
    /// </summary>
    public class ChameleonException : ApplicationException
    {
        private readonly int m_handle;

        public ChameleonException(string msg, int handle) : base(msg)
        {
            m_handle = handle;
        }

        public static void ThrowChameleonException(string msg)
        {
            throw new ChameleonException(msg, 0);
        }

        public int Code()
        {
            return m_handle;
        }
    }
}
