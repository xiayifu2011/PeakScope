using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PeakScope
{
    [DataContract]
    internal sealed class AppSettings
    {
        [DataMember(Name = "dark")] public bool Dark = true;
        [DataMember(Name = "metrics")] public List<string> SelectedMetrics = new List<string> { "cpu", "gpu", "mem" };
        [DataMember(Name = "topN")] public int TopN = 5;
        [DataMember(Name = "interval")] public int IntervalMs = 1000;
        [DataMember(Name = "onTop")] public bool AlwaysOnTop = false;
        [DataMember(Name = "mini")] public bool MiniMode = false;
        [DataMember(Name = "x")] public int WindowX = int.MinValue;
        [DataMember(Name = "y")] public int WindowY = int.MinValue;
        [DataMember(Name = "w")] public int WindowW = 0;
        [DataMember(Name = "h")] public int WindowH = 0;
        [DataMember(Name = "bubbleSeen")] public bool BubbleSeen = false;

        public static string DirectoryPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PeakScope");
                try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
                return dir;
            }
        }

        public static string FilePath { get { return Path.Combine(DirectoryPath, "settings.json"); } }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var ser = new DataContractJsonSerializer(typeof(AppSettings));
                        var s = (AppSettings)ser.ReadObject(fs);
                        if (s != null) return s.Sanitize();
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        private AppSettings Sanitize()
        {
            var valid = new List<string>();
            if (SelectedMetrics != null)
            {
                foreach (var m in SelectedMetrics)
                    if (!valid.Contains(m) && (m == "cpu" || m == "gpu" || m == "mem" || m == "disk" || m == "net" || m == "power"))
                        valid.Add(m);
            }
            if (valid.Count == 0) valid.AddRange(new[] { "cpu", "gpu", "mem" });
            SelectedMetrics = valid;
            if (TopN < 3) TopN = 3;
            if (TopN > 5) TopN = 5;
            if (IntervalMs < 500) IntervalMs = 500;
            if (IntervalMs > 3000) IntervalMs = 3000;
            return this;
        }

        public void Save()
        {
            try
            {
                using (var fs = File.Create(FilePath))
                {
                    var ser = new DataContractJsonSerializer(typeof(AppSettings));
                    ser.WriteObject(fs, this);
                }
            }
            catch { }
        }
    }
}
