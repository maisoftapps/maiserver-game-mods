using System.IO;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// BepInEx/maiServer/status.json, replaced whole each time so a reader never
    /// sees half of one: written beside it, then renamed over it.
    /// </summary>
    internal sealed class StatusFile
    {
        private readonly string _path;

        public StatusFile(string bepInExRoot) => _path = Path.Combine(Path.Combine(bepInExRoot, "maiServer"), "status.json");

        public string Location => _path;

        public void Write(string contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, contents + "\n");
            if (File.Exists(_path)) File.Replace(tmp, _path, null);
            else File.Move(tmp, _path);
        }
    }
}
