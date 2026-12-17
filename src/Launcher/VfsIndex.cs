namespace UT2004Online;

/// <summary>
/// Reads the map names from the vanilla index of a VFS repack (.bin part 0).
/// The launcher runs outside the game process, so its own file presence checks cannot see the
/// virtual files inside the .bins. Under VFS, --host/--map and the intro-skip check (NoIntro)
/// must look in the index instead of on disk (otherwise every valid map is rejected).
/// </summary>
internal static class VfsIndex
{
    private const int Format = 2;
    private const int BinHeaderSize = 128;
    private const int IndexHeaderSize = 24;

    public static HashSet<string>? ReadMapNames(string vfsExe, Log log)
    {
        try
        {
            var bin = Path.ChangeExtension(vfsExe, ".bin");
            if (!File.Exists(bin)) { log.Warn($"VFS map-index: {Path.GetFileName(bin)} niet gevonden; mapcontrole op schijf."); return null; }
            using var fs = new FileStream(bin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[BinHeaderSize];
            fs.ReadExactly(head);
            if (System.Text.Encoding.ASCII.GetString(head, 0, 8) != "UT2KBIN2")
            {
                log.Warn("VFS map-index: dit is geen ruwe repack-.bin; mapcontrole op schijf.");
                return null;
            }
            int fmt = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(8));
            long idxLen = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(24));
            if (fmt != Format || idxLen <= IndexHeaderSize || idxLen > (64 << 20))
            {
                log.Warn($"VFS map-index: onverwacht formaat {fmt} of indexlengte {idxLen}; mapcontrole op schijf.");
                return null;
            }
            var idx = new byte[idxLen];
            fs.ReadExactly(idx);
            if (System.Text.Encoding.ASCII.GetString(idx, 0, 8) != "UT2KIDX2")
            {
                log.Warn("VFS map-index: index-magic klopt niet; mapcontrole op schijf.");
                return null;
            }
            int n = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(idx.AsSpan(12));
            if (n <= 0 || n > 100000) return null;
            var maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int o = IndexHeaderSize;
            for (int i = 0; i < n; i++)
            {
                if (o + 2 > idx.Length) break;
                int plen = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(idx.AsSpan(o)); o += 2;
                if (plen < 0 || o + plen + 8 + 4 + 8 + 32 > idx.Length) break;
                var path = System.Text.Encoding.UTF8.GetString(idx, o, plen).Replace('\\', '/'); o += plen;
                o += 8 + 4 + 8 + 32;
                if (path.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".ut2", StringComparison.OrdinalIgnoreCase))
                    maps.Add(Path.GetFileNameWithoutExtension(path));
            }
            log.Info($"VFS map-index: {maps.Count} maps uit {Path.GetFileName(bin)}.");
            return maps;
        }
        catch (Exception e)
        {
            log.Warn($"VFS map-index lezen mislukt ({e.Message}); mapcontrole op schijf.");
            return null;
        }
    }
}
