using System;
using System.Runtime.InteropServices;

namespace DeskCaption.Platform
{
    public static class Network
    {
        /// The connection costs by the megabyte (a phone hotspot, a data plan). Windows knows; false when it does not say.
        public static bool IsMetered()
        {
            object list = null;
            try
            {
                list = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")));
                ((INetworkCostManager)list).GetCost(out uint cost, IntPtr.Zero);
                return (
                        cost
                        & (
                            0x2 /* fixed */
                            | 0x4 /* variable */
                            | 0x40000 /* roaming */
                        )
                    ) != 0;
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException || e is ArgumentException)
            {
                return false;
            }
            finally
            {
                if (list != null)
                    Marshal.ReleaseComObject(list);
            }
        }

        [ComImport, Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface INetworkCostManager
        {
            void GetCost(out uint cost, IntPtr destination);
        }
    }
}
