using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace ModPack.PedImporter
{
    public static class CodeWalkerPackage
    {
        private const string PackageHash = "AF62AFB149C666F13FCC052CB42F7FCDF6B098E05DC4A6F88F7BB4ECF083ED3B";
        private const string Download = "https://files.gta5-mods.com/uploads/codewalker-gtav-interactive-3d-map/1cfcd8-CodeWalker30_dev46.zip";
        public const string Page = "https://www.gta5-mods.com/tools/codewalker-gtav-interactive-3d-map";
        public static string CachedZip { get { return Path.Combine(ToolData.DirectoryPath, "CodeWalker30_dev46.zip"); } }

        public static string Install(string bundledZip)
        {
            string path = File.Exists(bundledZip) ? bundledZip : CachedZip;
            if (!File.Exists(path))
            {
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var client = new WebClient())
                    {
                        client.Headers[HttpRequestHeader.Referer] = Page + "/download/165488";
                        using (var source = client.OpenRead(Download))
                        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            var buffer = new byte[81920];
                            int count;
                            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                if (file.Length + count > 3345015) throw new InvalidDataException("Размер загрузки CodeWalker изменился.");
                                file.Write(buffer, 0, count);
                            }
                        }
                    }
                    VerifyZip(temp);
                    File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            Resolve(path);
            return path;
        }

        private static void VerifyZip(string path)
        {
            using (var file = File.OpenRead(path))
                if (Digest(file) != PackageHash) throw new InvalidDataException("Не совпадает SHA-256 архива CodeWalker 30 dev46. Проверьте файл " + path);
        }

        // CodeWalker 30 dev46. Only these three files are used from the original distribution.
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string> {
            { "CodeWalker.Core.dll", "3D2BB91B35CF0D1888C12772A9AF25441ADEA3CCC8510A149FCF0D47C8E71CA8" },
            { "SharpDX.dll", "A0AF255EA4B09A8CDB995B8C6FD1075E46F098E23C2351C974E6DED9B8B620CF" },
            { "SharpDX.Mathematics.dll", "4C9615496970EA84320E2A6E99F8FB828E3C7790384DF5585D93FC368885D94E" }
        };

        private static string Digest(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        public static string Resolve(string input)
        {
            if (!Path.GetExtension(input).Equals(".zip", StringComparison.OrdinalIgnoreCase)) return input;
            VerifyZip(input);
            string dir = Path.Combine(ToolData.DirectoryPath, "CodeWalker30_dev46");
            Directory.CreateDirectory(dir);
            using (var zip = ZipFile.OpenRead(input))
            foreach (var pair in Known)
            {
                var entry = zip.GetEntry("CodeWalker30_dev46/" + pair.Key);
                if (entry == null || entry.Length > 8 * 1024 * 1024)
                    throw new InvalidDataException("Выберите исходный ZIP CodeWalker 30 dev46.");
                string path = Path.Combine(dir, pair.Key);
                using (var source = entry.Open())
                using (var buffer = new MemoryStream())
                {
                    byte[] chunk = new byte[81920];
                    int read;
                    while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        if (buffer.Length + read > entry.Length) throw new InvalidDataException("Повреждён ZIP CodeWalker.");
                        buffer.Write(chunk, 0, read);
                    }
                    buffer.Position = 0;
                    if (Digest(buffer) != pair.Value) throw new InvalidDataException("Не совпадает SHA-256 в ZIP: " + pair.Key);
                    if (!File.Exists(path))
                    {
                        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try { File.WriteAllBytes(tmp, buffer.ToArray()); File.Move(tmp, path); }
                        finally { if (File.Exists(tmp)) File.Delete(tmp); }
                    }
                }
                using (var file = File.OpenRead(path))
                    if (Digest(file) != pair.Value) throw new InvalidDataException("Изменена библиотека в кэше. Проверьте файл " + path);
            }
            return Path.Combine(dir, "CodeWalker.Core.dll");
        }
    }
}
