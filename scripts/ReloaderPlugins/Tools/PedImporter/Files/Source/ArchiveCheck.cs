using System;
using System.IO;

namespace ModPack.PedImporter
{
    // RPF entries can move when the directory grows. Compare their stored bytes at the new offsets.
    public sealed class ArchiveCheck : IDisposable
    {
        private readonly FileStream original, copy;
        private readonly byte[] left = new byte[131072], right = new byte[131072];

        public ArchiveCheck(string originalPath, string copyPath)
        {
            original = File.OpenRead(originalPath);
            try { copy = File.OpenRead(copyPath); }
            catch { original.Dispose(); throw; }
        }

        public void Verify(string name, long from, long to, long length)
        {
            if (from < 0 || to < 0 || length < 0 || from > original.Length - length || to > copy.Length - length)
                throw new InvalidDataException("Запись за пределами RPF: " + name);
            original.Position = from;
            copy.Position = to;
            while (length > 0)
            {
                int size = (int)Math.Min(length, left.Length);
                if (original.Read(left, 0, size) != size || copy.Read(right, 0, size) != size)
                    throw new EndOfStreamException("Не удалось прочитать запись RPF: " + name);
                for (int i = 0; i < size; i++)
                    if (left[i] != right[i]) throw new InvalidDataException("В копии RPF изменился старый файл: " + name);
                length -= size;
            }
        }

        public void Dispose() { original.Dispose(); copy.Dispose(); }
    }
}
