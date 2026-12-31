using System;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MusePet
{
    internal class PetConfig
    {
        public int PosX { get; set; }
        public int PosY { get; set; }
        public int EdgePeek { get; set; } // 0=none, -1=left, 1=right
        public int EdgePeekMargin { get; set; } // cursor px distance from screen edge, 0=disabled
        public bool HasSavedPosition { get; set; }
        public int PetSize { get; set; }
        public int OpacityPercent { get; set; }
        public bool AutoHideFullscreen { get; set; }
        public bool AttachChatToPet { get; set; }
        public bool TopMost { get; set; }
        public bool GravityToTaskbar { get; set; }
        public bool IdleBubbles { get; set; }
        public string ClickAction { get; set; } // "quick", "main", "poke"
        public string CustomImagePath { get; set; }
        public string ActiveCharacter { get; set; } // "muse", "agy"
        public string AgyModel { get; set; } // "gemini-helium", "gemini-4-hydrogen", "auto"
        public string AgyEffort { get; set; } // "low", "medium", "high", "xhigh"

        public PetConfig()
        {
            PosX = -1;
            PosY = -1;
            HasSavedPosition = false;
            EdgePeek = 0;
            EdgePeekMargin = 15;
            PetSize = 210;
            OpacityPercent = 100;
            AutoHideFullscreen = true;
            AttachChatToPet = true;
            TopMost = true;
            GravityToTaskbar = false;
            IdleBubbles = true;
            ClickAction = "quick";
            CustomImagePath = "";
            ActiveCharacter = "muse";
            AgyModel = "gemini-helium";
            AgyEffort = "high";
        }

        private static string _baseDirOverride;

        public static void SetBaseDir(string dir)
        {
            _baseDirOverride = dir;
        }

        public static string GetBaseDir()
        {
            if (!string.IsNullOrEmpty(_baseDirOverride))
            {
                return _baseDirOverride;
            }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        public static string GetConfigPath()
        {
            return Path.Combine(GetBaseDir(), "config.json");
        }

        public static PetConfig Load()
        {
            string path = GetConfigPath();
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    PetConfig cfg = ser.Deserialize<PetConfig>(json);
                    if (cfg != null)
                    {
                        if (cfg.PetSize < 110 || cfg.PetSize > 480) cfg.PetSize = 210;
                        if (cfg.EdgePeekMargin < 0 || cfg.EdgePeekMargin > 120) cfg.EdgePeekMargin = 15;
                        if (cfg.OpacityPercent < 30 || cfg.OpacityPercent > 100) cfg.OpacityPercent = 100;
                        if (string.IsNullOrEmpty(cfg.ClickAction)) cfg.ClickAction = "quick";
                        if (string.IsNullOrEmpty(cfg.ActiveCharacter)) cfg.ActiveCharacter = "muse";
                        if (string.IsNullOrEmpty(cfg.AgyModel)) cfg.AgyModel = "gemini-helium";
                        if (string.IsNullOrEmpty(cfg.AgyEffort)) cfg.AgyEffort = "high";
                        return cfg;
                    }
                }
            }
            catch
            {
            }
            return new PetConfig();
        }

        public void Save()
        {
            try
            {
                string path = GetConfigPath();
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(this);
                File.WriteAllText(path, json);
            }
            catch
            {
            }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key == null) return false;
                    object val = key.GetValue("MusePet");
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetAutoStart(bool enable)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string baseDir = GetBaseDir();
                        string vbs = Path.Combine(baseDir, "MusePet.vbs");
                        string ps1 = Path.Combine(baseDir, "MusePet.ps1");
                        string cmd;
                        if (File.Exists(vbs))
                        {
                            // Launch via GUI-subsystem wscript.exe so Windows never flashes/shows a console or Terminal window at login
                            cmd = "wscript.exe \"" + vbs + "\"";
                        }
                        else if (File.Exists(ps1))
                        {
                            cmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -STA -File \"" + ps1 + "\"";
                        }
                        else
                        {
                            cmd = "\"" + Application.ExecutablePath + "\"";
                        }
                        key.SetValue("MusePet", cmd);
                    }
                    else
                    {
                        key.DeleteValue("MusePet", false);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
