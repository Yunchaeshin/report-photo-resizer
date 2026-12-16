using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ReportPhoto
{
    internal static class ExplorerMenu
    {
        const string Id = "ReportPhoto.ResizeImage";
        const string Label = "보고서 사진 줄이기";
        const string Owner = "ReportPhoto.46F2838A.1";
        const string Marker = "ReportPhotoOwner";
        static readonly string[] Extensions = Photo.Formats.Split(';').Select(s => s.Substring(1)).ToArray();
        static readonly string Exe = Assembly.GetExecutingAssembly().Location;
        static readonly string Command = "\"" + Exe + "\" \"%1\"";

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);

        static string Verb(string ext) { return @"SystemFileAssociations\" + ext + @"\shell\" + Id; }

        public static bool IsRegistered
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + Id))
                    return key != null && (string)key.GetValue(Marker) == Owner;
            }
        }

        static void Set(RegistryKey parent, string child, string name, string value)
        {
            using (var key = parent.CreateSubKey(child)) key.SetValue(name, value, RegistryValueKind.String);
        }

        // Only touch app-owned verbs and our one OpenWithProgids value.
        // The extension defaults and Windows UserChoice are never written.
        internal static void Configure(RegistryKey classes, bool add)
        {
            var owned = Extensions.Select(Verb).Concat(new[] { Id }).ToList();
            foreach (var sub in owned)
            {
                using (var current = classes.OpenSubKey(sub))
                    if (current != null && (string)current.GetValue(Marker) != Owner)
                        throw new IOException("다른 프로그램이 사용하는 메뉴 항목이 있습니다.");
            }
            if (add)
            {
                using (var type = classes.CreateSubKey(Id))
                {
                    type.SetValue(Marker, Owner);
                    type.SetValue("", Label);
                    Set(type, "Application", "ApplicationName", Label);
                    Set(type, "Application", "ApplicationIcon", "\"" + Exe + "\",0");
                    Set(type, "DefaultIcon", "", "\"" + Exe + "\",0");
                    Set(type, @"shell\open", "MultiSelectModel", "Player");
                    Set(type, @"shell\open\command", "", Command);
                }
                foreach (var ext in Extensions)
                {
                    using (var verb = classes.CreateSubKey(Verb(ext)))
                    {
                        verb.SetValue(Marker, Owner);
                        verb.SetValue("", Label);
                        verb.SetValue("MUIVerb", Label);
                        verb.SetValue("Icon", "\"" + Exe + "\",0");
                        verb.SetValue("MultiSelectModel", "Player");
                        verb.SetValue("NeverDefault", "");
                        Set(verb, "command", "", Command);
                    }
                    Set(classes, ext + @"\OpenWithProgids", Id, "");
                }
            }
            else
            {
                foreach (var ext in Extensions)
                {
                    using (var list = classes.OpenSubKey(ext + @"\OpenWithProgids", true))
                        if (list != null) list.DeleteValue(Id, false);
                }
                foreach (var sub in owned) classes.DeleteSubKeyTree(sub, false);
            }
        }

        public static void Apply(bool add)
        {
            using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
                Configure(classes, add);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
