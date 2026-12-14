using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace BedrockVoiceChat.Client
{
    // Callers (often the game's render thread) only queue the line; a background thread does the file I/O,
    // so a slow disk or an antivirus scan of the log never stalls a frame.
    internal static class Log
    {
        static readonly ConcurrentQueue<string> Pending = new();
        static readonly AutoResetEvent Wake = new(false);
        static int _started;
        static string? _path;

        static string Path()
        {
            if (_path != null)
            {
                return _path;
            }

            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BedrockVoiceChat");

            Directory.CreateDirectory(dir);

            return _path = System.IO.Path.Combine(dir, "bedrockvoicechat.log");
        }

        public static void Write(string message)
        {
            try
            {
                if (Pending.Count > 5000)
                {
                    return;
                }
                Pending.Enqueue($"{DateTime.Now:HH::mm:ss.fff}  {message}{Environment.NewLine}");
                if (Interlocked.CompareExchange(ref _started, 1, 0) == 0)
                {
                    new Thread(Writer) { IsBackground = true, Name = "BVC log", Priority = ThreadPriority.BelowNormal }.Start();
                }
                Wake.Set();
            }
            catch
            {
                //
            }
        }

        static void Writer()
        {
            var sb = new StringBuilder();
            while (true)
            {
                Wake.WaitOne(500);
                if (Pending.IsEmpty)
                {
                    continue;
                }
                sb.Clear();
                while (Pending.TryDequeue(out string? line))
                {
                    sb.Append(line);
                }
                try
                {
                    File.AppendAllText(Path(), sb.ToString());
                }
                catch
                {
                    //
                }
            }
        }
    }
}
