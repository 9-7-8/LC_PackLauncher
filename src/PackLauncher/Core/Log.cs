using System;
using System.IO;

namespace PackLauncher.Core
{
    /// <summary>Writes to the window (through Line) and to a log file next to the profile.</summary>
    public sealed class Log
    {
        readonly object gate = new object();
        public string FilePath { get; private set; }
        public event Action<string> Line;

        public void SetFile(string path)
        {
            lock (gate)
            {
                FilePath = path;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
            }
        }

        public void Info(string message) => Write(message);
        public void Warn(string message) => Write("WARNING: " + message);
        public void Error(string message) => Write("ERROR: " + message);

        void Write(string message)
        {
            var stamped = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            lock (gate)
            {
                if (FilePath != null)
                {
                    try { File.AppendAllText(FilePath, stamped + Environment.NewLine); }
                    catch (IOException) { /* the window still shows it */ }
                }
            }
            Line?.Invoke(stamped);
        }
    }
}
