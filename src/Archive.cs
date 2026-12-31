using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TarStamp
{
    // One regular PAX entry per input. The first entry carries a fixed-width
    // comment. Its 64 hex characters are treated as ASCII zeroes when hashing.
    internal sealed class Archive
    {
        internal sealed class Result
        {
            internal string Path;
            internal long Size;
            internal int Files;
            internal bool Verified;
        }

        private sealed class Item
        {
            internal string Source, Name;
            internal bool Directory;
            internal long Size, Ticks;
            internal byte[] Digest;
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Encoding Ascii = Encoding.ASCII;
        private static readonly long Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        private const long OctalLimit = 8589934591L;
        private const int Block = 512;
        private const string Marker = "TarStamp-v1 SHA256=";
        private static readonly string Zeroes = new string('0', 64);
        private static readonly byte[] Comment = Ascii.GetBytes(Field("comment", Marker + Zeroes));
        private static readonly int Offset = Block + Comment.Length - 65;
        private static readonly byte[] Tail = new byte[Block * 2];

        private readonly byte[] buffer = new byte[1024 * 1024];
        private readonly Action<string, string, int> notify;
        private readonly CancellationToken stop;
        private readonly System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        private long lastUpdate = -1000;

        internal Archive(CancellationToken token, Action<string, string, int> progress)
        {
            stop = token;
            notify = progress;
        }

        private void Report(string phase, string detail, long done, long total, bool force = false)
        {
            stop.ThrowIfCancellationRequested();
            long now = watch.ElapsedMilliseconds;
            if (!force && now - lastUpdate < 90) return;
            lastUpdate = now;
            int percent = total == 0 ? 0 : (int)Math.Min(100, 100.0 * done / total);
            if (notify != null) notify(phase, detail, percent);
        }

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidDataException(message);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDiskFreeSpaceEx(string folder, out ulong available,
            out ulong capacity, out ulong free);

        private static void CheckSpace(string folder, long required)
        {
            ulong available, capacity, free;
            if (GetDiskFreeSpaceEx(folder, out available, out capacity, out free) && (ulong)required > available)
                throw new IOException(string.Format("空间不足。归档需要 {0:N0} 字节，当前可用 {1:N0} 字节。", required, available));
        }

        private static void CheckLink(FileSystemInfo item)
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("发现链接、联接点或云占位文件，请先移出或转为本地普通文件。\n" + item.FullName);
        }

        private List<Item> Scan(DirectoryInfo root, out long weight, out int files)
        {
            weight = 0;
            files = 0;
            List<Item> entries = new List<Item>();
            Stack<FileSystemInfo> stack = new Stack<FileSystemInfo>();
            stack.Push(root);
            int start = root.FullName.Length - root.Name.Length;
            while (stack.Count != 0)
            {
                FileSystemInfo info = stack.Pop();
                Report("扫描目录", info.Name, 0, 0);
                // NTFS directory enumeration can return a stale directory mtime.
                if (info is DirectoryInfo) info.Refresh();
                CheckLink(info);
                DirectoryInfo dir = info as DirectoryInfo;
                Item e = new Item();
                e.Source = info.FullName;
                e.Directory = dir != null;
                e.Name = e.Source.Substring(start).Replace('\\', '/') + (e.Directory ? "/" : "");
                e.Ticks = info.LastWriteTimeUtc.Ticks;
                if (e.Directory)
                {
                    FileSystemInfo[] children = dir.GetFileSystemInfos();
                    Array.Sort(children, (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
                    for (int i = children.Length - 1; i >= 0; --i) stack.Push(children[i]);
                }
                else
                {
                    e.Size = ((FileInfo)info).Length;
                    ++files;
                }
                int ext = Utf8.GetByteCount(ExtendedFields(e, entries.Count));
                weight = checked(weight + e.Size + Pad(e.Size) + 2L * Block + ext + Pad(ext));
                entries.Add(e);
            }
            return entries;
        }

        private static string Field(string key, string value)
        {
            string s = " " + key + "=" + value + "\n";
            int size = Utf8.GetByteCount(s);
            int length = size + 1;
            while (length != size + length.ToString(Inv).Length)
                length = size + length.ToString(Inv).Length;
            return length.ToString(Inv) + s;
        }

        private static void Put(byte[] block, int offset, string s)
        {
            Ascii.GetBytes(s, 0, s.Length, block, offset);
        }

        private static string Octal(long value, int width)
        {
            string s = Convert.ToString(value, 8);
            Require(s.Length <= width, "TAR 数值超出字段范围。");
            return s.PadLeft(width, '0');
        }

        private static byte[] Header(string name, long size, long seconds, char type)
        {
            byte[] h = new byte[Block];
            Put(h, 0, name);
            Put(h, 100, type == '5' ? "0000755" : "0000644");
            Put(h, 108, "0000000");
            Put(h, 116, "0000000");
            Put(h, 124, Octal(size <= OctalLimit ? size : 0, 11));
            Put(h, 136, Octal(seconds >= 0 && seconds <= OctalLimit ? seconds : 0, 11));
            Put(h, 148, "        ");
            h[156] = (byte)type;
            Put(h, 257, "ustar\0" + "00");
            Put(h, 329, "0000000");
            Put(h, 337, "0000000");
            int sum = 0;
            foreach (byte b in h) sum += b;
            Put(h, 148, Octal(sum, 6) + "\0 ");
            return h;
        }

        private static int Pad(long size)
        {
            return (int)((Block - size % Block) % Block);
        }

        private static string ExtendedFields(Item e, int index)
        {
            long ticks = e.Ticks - Epoch;
            string mtime = (ticks / (decimal)TimeSpan.TicksPerSecond).ToString("0.#######", Inv);
            string ext = (index == 0 ? Ascii.GetString(Comment) : "") +
                         Field("path", e.Name) + Field("mtime", mtime);
            if (e.Size > OctalLimit) ext += Field("size", e.Size.ToString(Inv));
            return ext;
        }

        private static byte[] Metadata(Item e, int index)
        {
            long seconds = (e.Ticks - Epoch) / TimeSpan.TicksPerSecond;
            byte[] pax = Utf8.GetBytes(ExtendedFields(e, index));
            string id = index.ToString(Inv);
            string fallback = e.Name;
            if (fallback.Length > 99 || Ascii.GetString(Ascii.GetBytes(fallback)) != fallback)
                fallback = "Entry-" + id + (e.Directory ? "/" : "");
            byte[] meta = new byte[2 * Block + pax.Length + Pad(pax.Length)];
            Header("PaxHeaders/" + id, pax.Length, seconds, 'x').CopyTo(meta, 0);
            pax.CopyTo(meta, Block);
            Header(fallback, e.Size, seconds, e.Directory ? '5' : '0').CopyTo(meta, meta.Length - Block);
            return meta;
        }

        private static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static void Hash(HashAlgorithm digest, byte[] bytes, int count)
        {
            digest.TransformBlock(bytes, 0, count, null, 0);
        }

        private static byte[] Finish(HashAlgorithm digest)
        {
            digest.TransformFinalBlock(Tail, 0, 0);
            return digest.Hash;
        }

        private static void Write(Stream output, HashAlgorithm all, byte[] data, int count)
        {
            output.Write(data, 0, count);
            Hash(all, data, count);
        }

        private void WriteArchive(FileStream output, List<Item> entries, long weight, bool verify)
        {
            long done = 0;
            using (SHA256 all = new SHA256CryptoServiceProvider())
            using (SHA256 file = new SHA256CryptoServiceProvider())
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    Item e = entries[i];
                    Report("正在打包", e.Name, done, weight);
                    byte[] metadata = Metadata(e, i);
                    Write(output, all, metadata, metadata.Length);
                    done += metadata.Length + Pad(e.Size);
                    if (e.Directory) continue;
                    string changed = "源文件在打包期间发生变化，请重新打包。\n" + e.Source;
                    FileInfo info = new FileInfo(e.Source);
                    CheckLink(info);
                    using (FileStream src = new FileStream(e.Source, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 65536, FileOptions.SequentialScan))
                    {
                        Require(src.Length == e.Size && info.LastWriteTimeUtc.Ticks == e.Ticks, changed);
                        if (verify) file.Initialize();
                        long left = e.Size;
                        while (left > 0)
                        {
                            Report("正在打包", e.Name, done, weight);
                            int n = src.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                            Require(n > 0, changed);
                            if (verify) Hash(file, buffer, n);
                            Write(output, all, buffer, n);
                            done += n;
                            left -= n;
                        }
                        if (verify) e.Digest = Finish(file);
                        Require(src.ReadByte() == -1 && File.GetLastWriteTimeUtc(e.Source).Ticks == e.Ticks, changed);
                    }
                    Write(output, all, Tail, Pad(e.Size));
                }
                Write(output, all, Tail, Tail.Length);
                byte[] stamp = Ascii.GetBytes(Hex(Finish(all)));
                output.Position = Offset;
                output.Write(stamp, 0, stamp.Length);
                output.Flush(true);
                Report("已写入", "完成写入并刷新文件", 1, 1, true);
            }
        }
        private static void ReadExact(Stream input, byte[] data, int count)
        {
            int pos = 0;
            while (pos < count)
            {
                int read = input.Read(data, pos, count - pos);
                Require(read > 0, "归档意外结束，可能被截断。");
                pos += read;
            }
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false;
            return true;
        }

        private static string ReadStamp(FileStream input)
        {
            Require(input.Length >= 5L * Block && input.Length % Block == 0, "文件长度异常或归档截断。");
            byte[] field = new byte[Comment.Length];
            input.Position = Block;
            ReadExact(input, field, field.Length);
            string saved = Ascii.GetString(field, Offset - Block, 64);
            Ascii.GetBytes(Zeroes).CopyTo(field, Offset - Block);
            Require(Same(field, Comment), "未找到 TarStamp 校验值。请选择本工具生成的 TAR 包。");
            input.Position = 0;
            return saved;
        }

        // Match header, path, size and data in the order written. Only file
        // digests are retained in memory, never another copy of the source.
        private void CompareEntries(FileStream input, SHA256 all, List<Item> entries)
        {
            using (SHA256 file = new SHA256CryptoServiceProvider())
            {
                for (int i = 0; i < entries.Count; ++i)
                {
                    Item e = entries[i];
                    Report("逐文件校验", e.Name, input.Position, input.Length);
                    byte[] header = Metadata(e, i);
                    byte[] actual = new byte[header.Length];
                    ReadExact(input, actual, actual.Length);
                    if (i == 0) Ascii.GetBytes(Zeroes).CopyTo(actual, Offset);
                    Require(Same(actual, header), "文件路径、大小或头部异常。\n" + e.Name);
                    Hash(all, actual, actual.Length);
                    if (e.Directory) continue;
                    file.Initialize();
                    long left = e.Size;
                    while (left > 0)
                    {
                        Report("逐文件校验", e.Name, input.Position, input.Length);
                        int n = (int)Math.Min(left, buffer.Length);
                        ReadExact(input, buffer, n);
                        Hash(all, buffer, n);
                        Hash(file, buffer, n);
                        left -= n;
                    }
                    Require(Same(Finish(file), e.Digest), "文件内容校验失败。\n" + e.Name);
                    int padding = Pad(e.Size);
                    ReadExact(input, buffer, padding);
                    Hash(all, buffer, padding);
                }
            }
            ReadExact(input, buffer, Tail.Length);
            for (int j = 0; j < Tail.Length; ++j) Require(buffer[j] == 0, "TAR 结束标记异常。");
            Hash(all, buffer, Tail.Length);
            Require(input.Position == input.Length, "发现多余的归档数据。");
        }

        private long VerifyContent(string path, List<Item> entries)
        {
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, 65536, FileOptions.SequentialScan))
            using (SHA256 all = new SHA256CryptoServiceProvider())
            {
                string expected = ReadStamp(input);
                if (entries != null) CompareEntries(input, all, entries);
                else
                {
                    while (input.Position < input.Length)
                    {
                        Report("校验归档", Path.GetFileName(path), input.Position, input.Length);
                        int n = (int)Math.Min(input.Length - input.Position, buffer.Length);
                        ReadExact(input, buffer, n);
                        if (input.Position == n) Ascii.GetBytes(Zeroes).CopyTo(buffer, Offset);
                        Hash(all, buffer, n);
                    }
                }
                Require(Hex(Finish(all)) == expected, "校验失败。归档内容已改变或损坏。");
                Report("校验通过", "已核对包内 SHA-256", 1, 1, true);
                return input.Length;
            }
        }

        internal Result Verify(string path)
        {
            string full = Path.GetFullPath(path);
            return new Result { Path = full, Verified = true, Size = VerifyContent(full, null), Files = -1 };
        }

        private void Recheck(DirectoryInfo root, List<Item> entries)
        {
            long weight;
            int files;
            List<Item> now = Scan(new DirectoryInfo(root.FullName), out weight, out files);
            const string changed = "打包期间源目录发生变化，请停止写入后重试。";
            Require(entries.Count == now.Count, changed);
            for (int i = 0; i < entries.Count; ++i)
            {
                Item a = entries[i], b = now[i];
                Require(a.Name == b.Name && a.Size == b.Size && (a.Directory || a.Ticks == b.Ticks), changed + "\n" + a.Source);
            }
        }

        internal Result Pack(string source, bool verify, DateTime start)
        {
            DirectoryInfo root = new DirectoryInfo(Path.GetFullPath(source));
            Require(root.Exists && root.Parent != null, "请选择已有的文件夹。暂不支持直接打包盘符根目录。");
            root = new DirectoryInfo(root.FullName.TrimEnd(Path.DirectorySeparatorChar));
            CheckLink(root);
            string folder = root.Parent.FullName;
            string stem = root.Name;
            if (stem.Length > 200) stem = stem.Substring(0, char.IsHighSurrogate(stem[199]) ? 199 : 200);
            stem += "_" + start.ToString("yyyyMMdd-HHmmss", Inv);
            long weight;
            int files;
            List<Item> entries = Scan(root, out weight, out files);
            CheckSpace(folder, checked(weight + Tail.Length));
            string temp = Path.Combine(folder, ".tarstamp-" + Guid.NewGuid().ToString("N") + ".partial");
            bool owned = false;
            try
            {
                using (FileStream output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1024 * 1024, FileOptions.SequentialScan))
                {
                    owned = true;
                    WriteArchive(output, entries, weight, verify);
                }
                Require(new FileInfo(temp).Length == weight + Tail.Length, "写入字节数和计划不符。");
                if (verify)
                {
                    VerifyContent(temp, entries);
                    Report("复核源目录", "检查源文件是否改变", 0, 0, true);
                    Recheck(root, entries);
                }
                long size = new FileInfo(temp).Length;
                for (int i = 1; ; ++i)
                {
                    stop.ThrowIfCancellationRequested();
                    string suffix = i == 1 ? "" : "-" + i.ToString("00", Inv);
                    string target = Path.Combine(folder, stem + suffix + ".tar");
                    try { File.Move(temp, target); }
                    catch (IOException)
                    {
                        if (File.Exists(target) || Directory.Exists(target)) continue;
                        throw;
                    }
                    owned = false;
                    return new Result { Path = target, Files = files, Size = size, Verified = verify };
                }
            }
            finally
            {
                if (owned) File.Delete(temp);
            }
        }
    }
}
