using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PstViewer.Pst
{
    public sealed class PstFormatException : Exception
    {
        public PstFormatException(string message) : base(message) { }
    }

    /// <summary>Riferimento a un nodo: albero dati + albero sottonodi.</summary>
    internal struct NodeRef
    {
        public readonly uint Nid;
        public readonly ulong BidData;
        public readonly ulong BidSub;

        public NodeRef(uint nid, ulong bidData, ulong bidSub)
        {
            Nid = nid; BidData = bidData; BidSub = bidSub;
        }
    }

    /// <summary>
    /// Livello NDB del formato PST (MS-PST sez. 2.2). Il file viene aperto in sola lettura
    /// e non viene mai modificato.
    /// </summary>
    public sealed class PstFile : IDisposable
    {
        readonly FileStream _fs;
        readonly ulong _nbtRoot;
        readonly ulong _bbtRoot;
        readonly Dictionary<ulong, byte[]> _pageCache = new Dictionary<ulong, byte[]>();

        public string Path { get; }
        public bool IsUnicode { get; }
        public int CryptMethod { get; }
        public long FileSize => _fs.Length;

        /// <summary>Codifica usata per le stringhe a 8 bit (PT_STRING8).</summary>
        public Encoding AnsiEncoding { get; set; } = Encoding.Default;

        const int PageSize = 512;

        public PstFile(string path)
        {
            Path = path;
            _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.RandomAccess);
            try
            {
                if (_fs.Length < 564) throw new PstFormatException("File troppo piccolo per essere un PST.");
                var h = ReadAt(0, 564);
                if (h[0] != (byte)'!' || h[1] != (byte)'B' || h[2] != (byte)'D' || h[3] != (byte)'N')
                    throw new PstFormatException("Il file non è un PST/OST valido (firma mancante).");

                ushort ver = BitConverter.ToUInt16(h, 10);
                if (ver == 14 || ver == 15)
                {
                    IsUnicode = false;
                    _nbtRoot = BitConverter.ToUInt32(h, 188);
                    _bbtRoot = BitConverter.ToUInt32(h, 196);
                    CryptMethod = h[461];
                }
                else if (ver == 23)
                {
                    IsUnicode = true;
                    _nbtRoot = BitConverter.ToUInt64(h, 224);
                    _bbtRoot = BitConverter.ToUInt64(h, 240);
                    CryptMethod = h[513];
                }
                else if (ver >= 36)
                {
                    throw new PstFormatException("Formato con pagine da 4 KB (OST di Outlook 2013+) non supportato.");
                }
                else
                {
                    throw new PstFormatException("Versione PST non riconosciuta: " + ver);
                }
            }
            catch
            {
                _fs.Dispose();
                throw;
            }
        }

        public void Dispose() => _fs.Dispose();

        internal byte[] ReadAt(ulong offset, int length)
        {
            if (offset + (ulong)length > (ulong)_fs.Length)
                throw new PstFormatException("Riferimento oltre la fine del file (file danneggiato?).");
            var buf = new byte[length];
            _fs.Position = (long)offset;
            int read = 0;
            while (read < length)
            {
                int n = _fs.Read(buf, read, length - read);
                if (n <= 0) throw new EndOfStreamException();
                read += n;
            }
            return buf;
        }

        byte[] ReadPage(ulong ib)
        {
            if (_pageCache.TryGetValue(ib, out var p)) return p;
            p = ReadAt(ib, PageSize);
            if (_pageCache.Count > 4096) _pageCache.Clear();
            _pageCache[ib] = p;
            return p;
        }

        ulong ReadId(byte[] b, int off) => IsUnicode ? BitConverter.ToUInt64(b, off) : BitConverter.ToUInt32(b, off);
        int IdSize => IsUnicode ? 8 : 4;

        /// <summary>Cerca una chiave nel B-tree (NBT o BBT). Restituisce la pagina foglia e l'offset dell'entry.</summary>
        bool FindInTree(ulong root, ulong key, bool maskBit0, out byte[] page, out int entryOffset)
        {
            page = null; entryOffset = -1;
            if (maskBit0) key &= ~1UL;
            int cEntOff = IsUnicode ? 488 : 496;
            ulong ib = root;
            for (int depth = 0; depth < 32; depth++)
            {
                var p = ReadPage(ib);
                int cEnt = p[cEntOff];
                int cbEnt = p[cEntOff + 2];
                int cLevel = p[cEntOff + 3];
                if (cbEnt == 0) return false;
                if (cLevel == 0)
                {
                    // ricerca binaria sulla foglia
                    int lo = 0, hi = cEnt - 1;
                    while (lo <= hi)
                    {
                        int mid = (lo + hi) / 2;
                        ulong k = ReadId(p, mid * cbEnt);
                        if (maskBit0) k &= ~1UL;
                        if (k == key) { page = p; entryOffset = mid * cbEnt; return true; }
                        if (k < key) lo = mid + 1; else hi = mid - 1;
                    }
                    return false;
                }
                int found = -1;
                for (int i = 0; i < cEnt; i++)
                {
                    ulong k = ReadId(p, i * cbEnt);
                    if (maskBit0) k &= ~1UL;
                    if (k <= key) found = i; else break;
                }
                if (found < 0) return false;
                // BTENTRY: btkey, BREF(bid, ib)
                ib = ReadId(p, found * cbEnt + 2 * IdSize);
            }
            return false;
        }

        internal bool TryGetNode(uint nid, out NodeRef node)
        {
            node = default(NodeRef);
            if (!FindInTree(_nbtRoot, nid, false, out var p, out int o)) return false;
            // NBTENTRY: nid, bidData, bidSub, nidParent
            node = new NodeRef(nid, ReadId(p, o + IdSize), ReadId(p, o + 2 * IdSize));
            return true;
        }

        internal byte[] ReadBlock(ulong bid)
        {
            if (!FindInTree(_bbtRoot, bid, true, out var p, out int o))
                throw new PstFormatException($"Blocco 0x{bid:X} non trovato (file danneggiato?).");
            // BBTENTRY: BREF(bid, ib), cb, cRef
            ulong ib = ReadId(p, o + IdSize);
            int cb = BitConverter.ToUInt16(p, o + 2 * IdSize);
            var data = ReadAt(ib, cb);
            bool isInternal = (bid & 0x2) != 0;
            if (!isInternal)
            {
                if (CryptMethod == 1) PstCrypto.DecodePermute(data);
                else if (CryptMethod == 2) PstCrypto.DecodeCyclic(data, (uint)bid);
            }
            return data;
        }

        /// <summary>Legge l'albero dati di un nodo come lista di blocchi foglia.</summary>
        internal List<byte[]> ReadDataBlocks(ulong bid)
        {
            var list = new List<byte[]>();
            if (bid != 0) CollectData(bid, list, 0);
            return list;
        }

        void CollectData(ulong bid, List<byte[]> list, int depth)
        {
            if (depth > 4) throw new PstFormatException("Albero dati troppo profondo.");
            var b = ReadBlock(bid);
            if ((bid & 0x2) == 0) { list.Add(b); return; }
            // XBLOCK / XXBLOCK: btype=1, cLevel, cEnt, lcbTotal, rgbid
            if (b.Length < 8 || b[0] != 0x01) throw new PstFormatException("XBLOCK non valido.");
            int cEnt = BitConverter.ToUInt16(b, 2);
            for (int i = 0; i < cEnt; i++)
                CollectData(ReadId(b, 8 + i * IdSize), list, depth + 1);
        }

        internal byte[] ReadData(ulong bid)
        {
            var blocks = ReadDataBlocks(bid);
            if (blocks.Count == 1) return blocks[0];
            int total = 0;
            foreach (var b in blocks) total += b.Length;
            var res = new byte[total];
            int pos = 0;
            foreach (var b in blocks) { Buffer.BlockCopy(b, 0, res, pos, b.Length); pos += b.Length; }
            return res;
        }

        /// <summary>Legge l'albero dei sottonodi (SLBLOCK/SIBLOCK).</summary>
        internal Dictionary<uint, NodeRef> ReadSubnodes(ulong bidSub)
        {
            var d = new Dictionary<uint, NodeRef>();
            if (bidSub != 0) CollectSub(bidSub, d, 0);
            return d;
        }

        void CollectSub(ulong bid, Dictionary<uint, NodeRef> d, int depth)
        {
            if (depth > 4) throw new PstFormatException("Albero sottonodi troppo profondo.");
            var b = ReadBlock(bid);
            if (b.Length < 4 || b[0] != 0x02) throw new PstFormatException("SLBLOCK/SIBLOCK non valido.");
            int cLevel = b[1];
            int cEnt = BitConverter.ToUInt16(b, 2);
            int off = IsUnicode ? 8 : 4;
            int sz = IdSize;
            if (cLevel == 0)
            {
                for (int i = 0; i < cEnt; i++)
                {
                    int o = off + i * 3 * sz;
                    uint nid = (uint)ReadId(b, o);
                    d[nid] = new NodeRef(nid, ReadId(b, o + sz), ReadId(b, o + 2 * sz));
                }
            }
            else
            {
                for (int i = 0; i < cEnt; i++)
                    CollectSub(ReadId(b, off + i * 2 * sz + sz), d, depth + 1);
            }
        }
    }
}
