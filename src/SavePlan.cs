using System;
using System.IO;
using System.Text.RegularExpressions;

namespace ReportPhoto
{
    internal enum Location { Custom, Beside, Child }
    internal enum Naming { Original, Prefix, Suffix }

    // Capture UI choices once per batch. Relative destinations are resolved
    // for every source, including batches assembled from different folders.
    internal sealed class SavePlan
    {
        public readonly Location Mode;
        public readonly Naming NameMode;
        public readonly string CustomFolder, ChildName, Label;

        public SavePlan(Location mode, string folder, string child, Naming naming, string label)
        {
            Mode = mode;
            CustomFolder = folder;
            ChildName = child.Trim();
            NameMode = naming;
            Label = naming == Naming.Original ? "" : label;
        }

        public bool NeedsFolder { get { return Mode == Location.Custom && string.IsNullOrEmpty(CustomFolder); } }

        public static bool ValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.EndsWith(".") || name.EndsWith(" ") ||
                name.Length > 255 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            return !Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public string Error
        {
            get
            {
                if (Mode == Location.Child && !ValidName(ChildName))
                    return "하위 폴더 이름 하나만 입력해 주세요. 경로나 특수 문자는 사용할 수 없습니다.";
                if (NameMode != Naming.Original &&
                    (string.IsNullOrWhiteSpace(Label) || Label.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                    return "파일 이름에 추가할 문구를 확인해 주세요. 경로 문자는 사용할 수 없습니다.";
                return null;
            }
        }

        public string FolderFor(string path)
        {
            if (Mode == Location.Custom) return CustomFolder;
            string parent = Path.GetDirectoryName(path);
            return Mode == Location.Beside ? parent : Path.Combine(parent, ChildName);
        }

        public string StemFor(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (NameMode == Naming.Prefix) return Label + name;
            if (NameMode == Naming.Suffix) return name + Label;
            return name;
        }

        public SavedPhoto Save(string path, int kb, System.Threading.CancellationToken stop)
        {
            if (Error != null || NeedsFolder) throw new InvalidDataException(Error ?? "저장할 폴더를 선택해 주세요.");
            return Photo.Save(path, FolderFor(path), kb, stop, StemFor(path));
        }
    }
}
