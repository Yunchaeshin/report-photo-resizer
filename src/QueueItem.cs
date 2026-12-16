using System;
using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;

namespace ReportPhoto
{
    internal sealed class QueueItem : INotifyPropertyChanged
    {
        public readonly string Source;
        public long Bytes;
        public SavedPhoto Result;
        public string Error;
        public bool Running;
        public bool Locked;

        public QueueItem(string path)
        {
            Source = path;
            Bytes = new FileInfo(path).Length;
        }

        public static string Format(long count)
        {
            if (count < 1000) return count + " B";
            if (count < 1000000) return (count / 1000d).ToString("0.#") + " KB";
            if (count < 1000000000) return (count / 1000000d).ToString("0.##") + " MB";
            return (count / 1000000000d).ToString("0.##") + " GB";
        }

        public BitmapSource Thumb { get; set; }
        public string Name { get { return Path.GetFileName(Source); } }
        public string OutputLabel
        {
            get
            {
                if (Result == null) return "";
                string name = Path.GetFileName(Result.Path);
                return name.Equals(Name, StringComparison.OrdinalIgnoreCase) ? "" : "→ " + name;
            }
        }
        public string Before { get { return Format(Bytes); } }
        public string After { get { return Result != null ? Format(Result.After) : "—"; } }
        public string Size { get { return Result != null ? Result.Width + " × " + Result.Height : "—"; } }
        public bool Removable { get { return !Locked; } }
        public string State
        {
            get
            {
                if (Running) return "저장 중";
                if (Error != null) return "오류";
                if (Result != null) return Result.Copied ? "원본 복사" : "완료";
                return "대기";
            }
        }
        public string Badge
        {
            get { return Error != null ? "#FDEAE7" : Running ? "#E0EEFF" : Result != null ? "#DBF4EC" : "#EDF1F4"; }
        }
        public string Ink
        {
            get { return Error != null ? "#A63720" : Running ? "#205A97" : Result != null ? "#076553" : "#596D78"; }
        }
        public string Detail
        {
            get
            {
                if (Error != null) return Error + "\n" + Source;
                if (Result == null) return Source;
                return Source + "\n→ " + Result.Path +
                    (Result.Copied ? "\n이미 설정 용량 이내여서 원본과 똑같이 복사했습니다." : "");
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh()
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(null));
        }
    }
}
