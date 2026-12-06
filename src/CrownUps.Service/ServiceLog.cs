using System;
using System.IO;

namespace CrownUps.Service
{
    /// <summary>Plain-text diagnostic log (service.log), rotated at 2 MB.</summary>
    internal static class ServiceLog
    {
        private static readonly object Lock = new object();
        private static string _path;
        public static bool EchoToConsole { get; set; }

        public static void Init(string path)
        {
            _path = path;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
        }

        public static void Write(string message)
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}";
            if (EchoToConsole) Console.WriteLine(line);
            if (_path == null) return;
            lock (Lock)
            {
                try
                {
                    var fi = new FileInfo(_path);
                    if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                    {
                        string old = _path + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(_path, old);
                    }
                    File.AppendAllText(_path, line + Environment.NewLine);
                }
                catch { }
            }
        }
    }
}
