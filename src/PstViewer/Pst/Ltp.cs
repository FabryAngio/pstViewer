using System;
using System.Collections.Generic;
using System.Text;

namespace PstViewer.Pst
{
    /// <summary>Tipi di proprietà MAPI usati dal viewer.</summary>
    internal static class PropType
    {
        public const ushort Int16 = 0x0002;
        public const ushort Int32 = 0x0003;
        public const ushort Float = 0x0004;
        public const ushort Double = 0x0005;
        public const ushort Currency = 0x0006;
        public const ushort AppTime = 0x0007;
        public const ushort Error = 0x000A;
        public const ushort Boolean = 0x000B;
        public const ushort Object = 0x000D;
        public const ushort Int64 = 0x0014;
        public const ushort String8 = 0x001E;
        public const ushort Unicode = 0x001F;
        public const ushort SysTime = 0x0040;
        public const ushort Guid = 0x0048;
        public const ushort Binary = 0x0102;

        /// <summary>Dimensione dei tipi a lunghezza fissa (0 = variabile).</summary>
        public static int FixedSize(ushort type)
        {
            switch (type)
            {
                case Boolean: return 1;
                case Int16: return 2;
                case Int32: case Float: case Error: return 4;
                case Double: case Currency: case AppTime: case Int64: case SysTime: return 8;
                default: return 0;
            }
        }
    }

    /// <summary>Un nodo (top-level o sottonodo) con i suoi sottonodi caricati su richiesta.</summary>
    internal sealed class PstNode
    {
        public readonly PstFile File;
        public readonly NodeRef Ref;
        Dictionary<uint, NodeRef> _subs;

        public PstNode(PstFile file, NodeRef r) { File = file; Ref = r; }

        public Dictionary<uint, NodeRef> Subnodes => _subs ?? (_subs = File.ReadSubnodes(Ref.BidSub));

        public PstNode GetSubnode(uint nid) => Subnodes.TryGetValue(nid, out var r) ? new PstNode(File, r) : null;
    }

    /// <summary>Heap-on-Node (MS-PST 2.3.1).</summary>
    internal sealed class Heap
    {
        readonly List<byte[]> _blocks;
        public readonly PstNode Node;
        public readonly byte ClientSig;
        public readonly uint UserRoot;

        public Heap(PstNode node)
        {
            Node = node;
            _blocks = node.File.ReadDataBlocks(node.Ref.BidData);
            if (_blocks.Count == 0 || _blocks[0].Length < 12 || _blocks[0][2] != 0xEC)
                throw new PstFormatException("Heap-on-Node non valido.");
            ClientSig = _blocks[0][3];
            UserRoot = BitConverter.ToUInt32(_blocks[0], 4);
        }

        public byte[] Get(uint hid)
        {
            if (hid == 0) return new byte[0];
            int index = (int)((hid >> 5) & 0x7FF);
            int blockIndex = (int)(hid >> 16);
            if (blockIndex >= _blocks.Count) throw new PstFormatException("HID fuori intervallo.");
            var b = _blocks[blockIndex];
            int ibHnpm = BitConverter.ToUInt16(b, 0);
            int cAlloc = BitConverter.ToUInt16(b, ibHnpm);
            if (index < 1 || index > cAlloc) throw new PstFormatException("HID non valido.");
            int start = BitConverter.ToUInt16(b, ibHnpm + 4 + (index - 1) * 2);
            int end = BitConverter.ToUInt16(b, ibHnpm + 4 + index * 2);
            if (end < start || end > b.Length) throw new PstFormatException("Allocazione heap non valida.");
            var res = new byte[end - start];
            Buffer.BlockCopy(b, start, res, 0, res.Length);
            return res;
        }

        /// <summary>Legge un HNID: HID nell'heap oppure NID di un sottonodo.</summary>
        public byte[] ReadHnid(uint hnid)
        {
            if (hnid == 0) return new byte[0];
            if ((hnid & 0x1F) == 0) return Get(hnid);
            var sub = Node.GetSubnode(hnid);
            if (sub == null) return new byte[0];
            return Node.File.ReadData(sub.Ref.BidData);
        }

        /// <summary>Legge tutti i record di un BTH (MS-PST 2.3.2).</summary>
        public List<KeyValuePair<byte[], byte[]>> ReadBth(uint hidHeader)
        {
            var res = new List<KeyValuePair<byte[], byte[]>>();
            var hdr = Get(hidHeader);
            if (hdr.Length < 8 || hdr[0] != 0xB5) throw new PstFormatException("BTH non valido.");
            int cbKey = hdr[1], cbEnt = hdr[2], levels = hdr[3];
            uint root = BitConverter.ToUInt32(hdr, 4);
            if (root != 0) WalkBth(root, levels, cbKey, cbEnt, res, 0);
            return res;
        }

        void WalkBth(uint hid, int level, int cbKey, int cbEnt, List<KeyValuePair<byte[], byte[]>> res, int depth)
        {
            if (depth > 8) return;
            var data = Get(hid);
            if (level == 0)
            {
                int rec = cbKey + cbEnt;
                for (int o = 0; o + rec <= data.Length; o += rec)
                {
                    var k = new byte[cbKey];
                    var v = new byte[cbEnt];
                    Buffer.BlockCopy(data, o, k, 0, cbKey);
                    Buffer.BlockCopy(data, o + cbKey, v, 0, cbEnt);
                    res.Add(new KeyValuePair<byte[], byte[]>(k, v));
                }
            }
            else
            {
                int rec = cbKey + 4;
                for (int o = 0; o + rec <= data.Length; o += rec)
                    WalkBth(BitConverter.ToUInt32(data, o + cbKey), level - 1, cbKey, cbEnt, res, depth + 1);
            }
        }
    }

    /// <summary>Sorgente di proprietà MAPI (Property Context o riga di una tabella).</summary>
    internal abstract class PropertyBag
    {
        public Encoding AnsiEncoding;

        public abstract bool TryGetRaw(ushort id, out ushort type, out byte[] value);

        public bool Has(ushort id) => TryGetRaw(id, out _, out _);

        public string GetString(ushort id)
        {
            if (!TryGetRaw(id, out var t, out var v)) return null;
            if (t == PropType.Unicode) return Encoding.Unicode.GetString(v).TrimEnd('\0');
            if (t == PropType.String8) return (AnsiEncoding ?? Encoding.Default).GetString(v).TrimEnd('\0');
            return null;
        }

        public int? GetInt(ushort id)
        {
            if (!TryGetRaw(id, out var t, out var v)) return null;
            switch (t)
            {
                case PropType.Int16: return v.Length >= 2 ? BitConverter.ToInt16(v, 0) : (int?)null;
                case PropType.Int32: return v.Length >= 4 ? BitConverter.ToInt32(v, 0) : (int?)null;
                case PropType.Boolean: return v.Length >= 1 ? v[0] : (int?)null;
                case PropType.Int64: return v.Length >= 8 ? (int)BitConverter.ToInt64(v, 0) : (int?)null;
                default: return null;
            }
        }

        public long? GetLong(ushort id)
        {
            if (!TryGetRaw(id, out var t, out var v)) return null;
            if (t == PropType.Int64 && v.Length >= 8) return BitConverter.ToInt64(v, 0);
            var i = GetInt(id);
            return i;
        }

        public bool GetBool(ushort id)
        {
            if (!TryGetRaw(id, out var t, out var v)) return false;
            if (t == PropType.Boolean) return v.Length > 0 && v[0] != 0;
            return (GetInt(id) ?? 0) != 0;
        }

        public DateTime? GetTime(ushort id)
        {
            if (!TryGetRaw(id, out var t, out var v) || t != PropType.SysTime || v.Length < 8) return null;
            long ft = BitConverter.ToInt64(v, 0);
            if (ft <= 0 || ft > 2650467743999999999L) return null;
            try { return DateTime.FromFileTimeUtc(ft).ToLocalTime(); }
            catch { return null; }
        }

        public byte[] GetBinary(ushort id)
        {
            if (!TryGetRaw(id, out var t, out var v)) return null;
            return v;
        }
    }

    /// <summary>Property Context (MS-PST 2.3.3).</summary>
    internal sealed class PropertyContext : PropertyBag
    {
        readonly Heap _heap;
        readonly Dictionary<ushort, KeyValuePair<ushort, uint>> _props = new Dictionary<ushort, KeyValuePair<ushort, uint>>();

        public PstNode Node => _heap.Node;

        public PropertyContext(PstNode node)
        {
            AnsiEncoding = node.File.AnsiEncoding;
            _heap = new Heap(node);
            if (_heap.ClientSig != 0xBC) throw new PstFormatException("Property Context non valido.");
            foreach (var kv in _heap.ReadBth(_heap.UserRoot))
            {
                if (kv.Key.Length < 2 || kv.Value.Length < 6) continue;
                ushort id = BitConverter.ToUInt16(kv.Key, 0);
                ushort type = BitConverter.ToUInt16(kv.Value, 0);
                uint val = BitConverter.ToUInt32(kv.Value, 2);
                _props[id] = new KeyValuePair<ushort, uint>(type, val);
            }
        }

        public IEnumerable<ushort> PropertyIds => _props.Keys;

        /// <summary>Valore grezzo (HNID o valore inline) di una proprietà.</summary>
        public bool TryGetHnid(ushort id, out ushort type, out uint hnid)
        {
            type = 0; hnid = 0;
            if (!_props.TryGetValue(id, out var p)) return false;
            type = p.Key; hnid = p.Value;
            return true;
        }

        public override bool TryGetRaw(ushort id, out ushort type, out byte[] value)
        {
            value = null; type = 0;
            if (!_props.TryGetValue(id, out var p)) return false;
            type = p.Key;
            int fixedSize = PropType.FixedSize(type);
            try
            {
                if (fixedSize > 0 && fixedSize <= 4)
                {
                    value = BitConverter.GetBytes(p.Value);
                }
                else
                {
                    value = _heap.ReadHnid(p.Value);
                }
            }
            catch (PstFormatException)
            {
                return false;
            }
            return true;
        }
    }

    internal struct TableColumn
    {
        public ushort Id;
        public ushort Type;
        public int Offset;
        public int Size;
        public int Bit;
    }

    /// <summary>Table Context (MS-PST 2.3.4).</summary>
    internal sealed class TableContext
    {
        readonly Heap _heap;
        readonly Dictionary<ushort, TableColumn> _cols = new Dictionary<ushort, TableColumn>();
        readonly List<KeyValuePair<byte[], int>> _rows = new List<KeyValuePair<byte[], int>>();
        readonly int _rowSize;
        readonly int _bitmapOffset;

        public int RowCount => _rows.Count;

        public TableContext(PstNode node)
        {
            _heap = new Heap(node);
            if (_heap.ClientSig != 0x7C) throw new PstFormatException("Table Context non valido.");
            var info = _heap.Get(_heap.UserRoot);
            if (info.Length < 22 || info[0] != 0x7C) throw new PstFormatException("TCINFO non valido.");
            int cCols = info[1];
            _bitmapOffset = BitConverter.ToUInt16(info, 6);
            _rowSize = BitConverter.ToUInt16(info, 8);
            uint hidRowIndex = BitConverter.ToUInt32(info, 10);
            uint hnidRows = BitConverter.ToUInt32(info, 14);
            for (int i = 0; i < cCols && 22 + i * 8 + 8 <= info.Length; i++)
            {
                int o = 22 + i * 8;
                uint tag = BitConverter.ToUInt32(info, o);
                var c = new TableColumn
                {
                    Type = (ushort)(tag & 0xFFFF),
                    Id = (ushort)(tag >> 16),
                    Offset = BitConverter.ToUInt16(info, o + 4),
                    Size = info[o + 6],
                    Bit = info[o + 7],
                };
                _cols[c.Id] = c;
            }

            if (hnidRows == 0 || _rowSize == 0) return;

            List<byte[]> blocks;
            if ((hnidRows & 0x1F) == 0)
            {
                blocks = new List<byte[]> { _heap.Get(hnidRows) };
            }
            else
            {
                var sub = node.GetSubnode(hnidRows);
                blocks = sub == null ? new List<byte[]>() : node.File.ReadDataBlocks(sub.Ref.BidData);
            }
            foreach (var b in blocks)
            {
                int n = b.Length / _rowSize;
                for (int i = 0; i < n; i++) _rows.Add(new KeyValuePair<byte[], int>(b, i * _rowSize));
            }

            // Il numero effettivo di righe è quello dell'indice (il row matrix può avere spazio in più).
            try
            {
                int indexed = _heap.ReadBth(hidRowIndex).Count;
                if (indexed < _rows.Count) _rows.RemoveRange(indexed, _rows.Count - indexed);
            }
            catch (PstFormatException) { }
        }

        public TableRow GetRow(int i) => new TableRow(this, _rows[i].Key, _rows[i].Value);

        public IEnumerable<TableRow> Rows
        {
            get { for (int i = 0; i < _rows.Count; i++) yield return GetRow(i); }
        }

        internal sealed class TableRow : PropertyBag
        {
            readonly TableContext _tc;
            readonly byte[] _block;
            readonly int _offset;

            public TableRow(TableContext tc, byte[] block, int offset)
            {
                _tc = tc; _block = block; _offset = offset;
                AnsiEncoding = tc._heap.Node.File.AnsiEncoding;
            }

            public uint RowId => BitConverter.ToUInt32(_block, _offset);

            public override bool TryGetRaw(ushort id, out ushort type, out byte[] value)
            {
                value = null; type = 0;
                if (!_tc._cols.TryGetValue(id, out var c)) return false;
                type = c.Type;
                int bm = _offset + _tc._bitmapOffset + c.Bit / 8;
                if (bm >= _block.Length || (_block[bm] & (1 << (7 - c.Bit % 8))) == 0) return false;
                int o = _offset + c.Offset;
                if (o + c.Size > _block.Length) return false;
                int fixedSize = PropType.FixedSize(c.Type);
                try
                {
                    if (fixedSize > 0)
                    {
                        value = new byte[Math.Max(fixedSize, 4)];
                        Buffer.BlockCopy(_block, o, value, 0, Math.Min(c.Size, value.Length));
                    }
                    else
                    {
                        value = _tc._heap.ReadHnid(BitConverter.ToUInt32(_block, o));
                    }
                }
                catch (PstFormatException)
                {
                    return false;
                }
                return true;
            }
        }
    }
}
