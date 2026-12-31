using System;
using System.Threading;
using System.Windows.Forms;

namespace MusePet
{
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            RunWithBaseDir(null);
        }

        [STAThread]
        public static void RunWithBaseDir(string baseDir)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "MusePet_SingleInstance_Mutex_v1", out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(baseDir))
                {
                    PetConfig.SetBaseDir(baseDir);
                }

                try
                {
                    NativeMethods.SetProcessDPIAware();
                }
                catch
                {
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new PetForm());
            }
        }
    }
}
