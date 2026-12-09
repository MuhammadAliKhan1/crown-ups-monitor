using System;
using System.Collections.Generic;
using System.IO;
using CrownUps.Core.Util;

namespace CrownUps.Core.Settings
{
    public sealed class SettingsStore
    {
        private readonly string _path;
        private readonly object _lock = new object();
        private AppSettings _current;

        public SettingsStore(string path)
        {
            _path = path;
            _current = Load();
        }

        public AppSettings Current
        {
            get { lock (_lock) return _current.Clone(); }
        }

        public List<string> Update(IDictionary<string, object> values)
        {
            lock (_lock)
            {
                var next = _current.Clone();
                var changed = next.Apply(values);
                if (changed.Count > 0)
                {
                    // Save first: if the file cannot be written, the change is reported as failed and not applied,
                    // so what the service does always matches what is on disk.
                    Save(next);
                    _current = next;
                }
                return changed;
            }
        }

        private AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (File.Exists(_path))
                {
                    var values = Json.Deserialize(File.ReadAllText(_path)) as IDictionary<string, object>;
                    if (values != null) s.Apply(values);
                }
                else
                {
                    Save(s);
                }
            }
            catch
            {
                // A damaged settings file must never stop the UPS protection: fall back to defaults.
            }
            return s;
        }

        private void Save(AppSettings s)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(s, indent: true));
            if (File.Exists(_path)) File.Replace(tmp, _path, null);
            else File.Move(tmp, _path);
        }
    }
}
