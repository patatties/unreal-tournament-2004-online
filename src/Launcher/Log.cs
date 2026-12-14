namespace UT2004Online;

public sealed class Log
{
    private readonly string? _path;
    private readonly bool _echo;
    private readonly object _lock = new();
    public Log(string? path, bool echo) { _path = path; _echo = echo; }

    public void Info(string m) => Write("INFO", m);
    public void Warn(string m) => Write("WARN", m);
    public void Error(string m) => Write("ERROR", m);

    private void Write(string lvl, string m)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{lvl}] {m}";
        lock (_lock)
        {
            if (_echo) Console.Error.WriteLine(line);
            if (_path == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                // Houd het log klein
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > 512 * 1024)
                    File.Move(_path, _path + ".1", true);
                File.AppendAllText(_path, line + Environment.NewLine);
            }
            catch { /* logging mag nooit blokkeren */ }
        }
    }
}
