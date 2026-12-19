// ENHANCED FS2 authoring and BAKED 2 recovery (BSP64 Enhanced Stage 7).
// The recovery codec deliberately has no editor or graphics dependencies.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CodeImp.DoomBuilder.IO
{
    public enum EnhancedKind { Floor, Ceiling, Volume, Wall }

    internal sealed class EnhancedRecord
    {
        internal readonly EnhancedKind Kind;
        internal readonly int Receptor, Donor;
        internal EnhancedRecord(EnhancedKind kind, int receptor, int donor)
        {
            Kind = kind; Receptor = receptor; Donor = donor;
        }
    }

    // Stored on the authored receptor; donor identity is independent of map indices.
    internal sealed class EnhancedReference
    {
        internal readonly EnhancedKind Kind;
        internal readonly string Donor;
        internal EnhancedReference(EnhancedKind kind, string donor)
        {
            Kind = kind; Donor = donor;
        }
    }

    internal static class EnhancedMapData
    {
        internal static readonly string[] CheckedNames = {
            "VERTEXES", "LINEDEFS", "SIDEDEFS", "SECTORS", "SEGS",
            "SSECTORS", "LEAFS", "NODES", "BLOCKMAP", "REJECT", "LIGHTS"
        };
        private const uint Absent = uint.MaxValue;
        private const int FixedSize = 164;
        private static readonly byte[] BakedPrefix = Encoding.ASCII.GetBytes("BAKED 2\n");

        private static void Require(bool condition, string message)
        {
            if(!condition) throw new InvalidDataException("ENHANCED: " + message);
        }

        internal static bool IsBaked(byte[] data)
        {
            if(data == null || data.Length < BakedPrefix.Length) return false;
            for(int i = 0; i < BakedPrefix.Length; i++)
                if(data[i] != BakedPrefix[i]) return false;
            return true;
        }

        private static uint ReadUInt(byte[] data, int offset)
        {
            return (uint)data[offset] | ((uint)data[offset + 1] << 8) |
                ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
        }

        private static uint[] MakeCrcTable()
        {
            uint[] table = new uint[256];
            for(uint i = 0; i < 256; i++)
            {
                uint c = i;
                for(int j = 0; j < 8; j++)
                    c = (c >> 1) ^ ((c & 1) != 0 ? 0xedb88320u : 0u);
                table[i] = c;
            }
            return table;
        }
        private static readonly uint[] CrcTable = MakeCrcTable();

        private static uint Crc(byte[] data, int start)
        {
            uint c = uint.MaxValue;
            for(int i = start; i < data.Length; i++)
                c = (c >> 8) ^ CrcTable[(c ^ data[i]) & 255u];
            return c ^ uint.MaxValue;
        }

        // Validate every checked baked lump before restoring anything. Missing
        // source lumps are represented by null; LIGHTS is checked but unchanged.
        internal static Dictionary<string, byte[]> Recover(byte[] data, IDictionary<string, byte[]> baked)
        {
            Require(IsBaked(data) && data.Length >= FixedSize, "unsupported or truncated BAKED 2 envelope.");
            Require(ReadUInt(data, 8) == Crc(data, 12), "recovery checksum mismatch.");
            uint authorLength = ReadUInt(data, 12);
            uint anchors = ReadUInt(data, 16);
            Require(authorLength > 0 && anchors <= 32768, "invalid recovery counts.");
            uint[] lengths = new uint[CheckedNames.Length];
            for(int i = 0; i < CheckedNames.Length; i++)
            {
                uint length = ReadUInt(data, 36 + i * 8);
                uint crc = ReadUInt(data, 40 + i * 8);
                byte[] current;
                baked.TryGetValue(CheckedNames[i], out current);
                Require(current == null ? length == Absent :
                    length == (uint)current.Length && crc == Crc(current, 0),
                    "baked " + CheckedNames[i] + " was modified; refusing to discard edits.");
                lengths[i] = length;
            }
            int position = FixedSize;
            Require(authorLength <= (uint)(data.Length - position), "invalid authoring payload length.");
            byte[] author = new byte[(int)authorLength];
            Buffer.BlockCopy(data, position, author, 0, author.Length);
            position += author.Length;
            Dictionary<string, byte[]> result = new Dictionary<string, byte[]>();
            for(int i = 0; i < CheckedNames.Length - 1; i++)
            {
                uint length = ReadUInt(data, 124 + i * 4);
                byte[] original = null;
                if(length != Absent)
                {
                    Require(length <= (uint)(data.Length - position), "truncated original " + CheckedNames[i] + ".");
                    original = new byte[(int)length];
                    Buffer.BlockCopy(data, position, original, 0, original.Length);
                    position += original.Length;
                }
                result.Add(CheckedNames[i], original);
            }
            Require((long)anchors * 8 == data.Length - position, "invalid anchor manifest length.");
            uint[] sizes = { 8, 16, 12, 24 };
            for(int i = 0; i < sizes.Length; i++)
                Require(lengths[i] != Absent && lengths[i] % sizes[i] == 0 &&
                    ReadUInt(data, 20 + i * 4) <= lengths[i] / sizes[i],
                    "invalid pre-overlay geometry counts.");
            for(int i = 0; i < (int)anchors; i++, position += 8)
                Require(ReadUInt(data, position) >= ReadUInt(data, 24) &&
                    ReadUInt(data, position) < lengths[1] / 16 &&
                    ReadUInt(data, position + 4) < lengths[3] / 24, "invalid anchor index.");
            Require(result["VERTEXES"] != null && result["VERTEXES"].Length % 8 == 0 &&
                result["LINEDEFS"] != null && result["LINEDEFS"].Length % 16 == 0 &&
                result["SIDEDEFS"] != null && result["SIDEDEFS"].Length % 12 == 0 &&
                result["SECTORS"] != null && result["SECTORS"].Length % 24 == 0,
                "invalid original geometry lengths.");
            Parse(author);
            result.Add("ENHANCED", author);
            return result;
        }

        internal static List<EnhancedRecord> Parse(byte[] data)
        {
            Require(data != null && data.Length > 0, "empty authoring metadata.");
            foreach(byte b in data) Require(b != 0 && b < 128, "non-ASCII authoring metadata.");
            List<EnhancedRecord> records = new List<EnhancedRecord>();
            HashSet<string> seen = new HashSet<string>();
            bool header = false;
            foreach(string raw in Encoding.ASCII.GetString(data).Split('\n'))
            {
                string line = raw;
                int comment = line.IndexOf('#');
                if(comment >= 0) line = line.Substring(0, comment);
                string[] w = line.Split(new char[] { ' ', '\t', '\r', '\v', '\f' }, StringSplitOptions.RemoveEmptyEntries);
                if(w.Length == 0) continue;
                if(!header)
                {
                    Require(w.Length == 1 && w[0] == "FS2", "expected FS2 header.");
                    header = true;
                    continue;
                }
                EnhancedKind kind;
                switch(w[0])
                {
                    case "surface":
                        Require(w.Length == 3 || w.Length == 4, "invalid surface relationship.");
                        Require(w.Length == 3 || w[3] == "floor" || w[3] == "ceiling", "invalid plane selector.");
                        kind = w.Length == 4 && w[3] == "ceiling" ? EnhancedKind.Ceiling : EnhancedKind.Floor;
                        break;
                    case "volume":
                        Require(w.Length == 3, "invalid volume relationship.");
                        kind = EnhancedKind.Volume;
                        break;
                    case "wall":
                        Require(w.Length == 3, "invalid wall relationship.");
                        kind = EnhancedKind.Wall;
                        break;
                    default: throw new InvalidDataException("ENHANCED: unknown directive " + w[0] + ".");
                }
                int receptor, donor;
                bool validReceptor = int.TryParse(w[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out receptor);
                bool validDonor = int.TryParse(w[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out donor);
                Require(validReceptor && validDonor && receptor >= 0 && donor >= 0 && receptor != donor,
                    "invalid relationship indices.");
                string key = ((int)kind).ToString(CultureInfo.InvariantCulture) + ":" +
                    receptor.ToString(CultureInfo.InvariantCulture) + ":" + donor.ToString(CultureInfo.InvariantCulture);
                Require(seen.Add(key), "duplicate relationship.");
                records.Add(new EnhancedRecord(kind, receptor, donor));
            }
            Require(header && records.Count > 0, "missing FS2 header or relationships.");
            return records;
        }

        // Null means there are no effects and no ENHANCED lump should be emitted.
        internal static byte[] Encode(IList<EnhancedRecord> records)
        {
            if(records.Count == 0) return null;
            StringBuilder text = new StringBuilder("FS2\n");
            foreach(EnhancedRecord record in records)
            {
                string directive = record.Kind == EnhancedKind.Wall ? "wall" :
                    record.Kind == EnhancedKind.Volume ? "volume" : "surface";
                text.Append(directive).Append(' ')
                    .Append(record.Receptor.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(record.Donor.ToString(CultureInfo.InvariantCulture));
                if(record.Kind == EnhancedKind.Floor) text.Append(" floor");
                if(record.Kind == EnhancedKind.Ceiling) text.Append(" ceiling");
                text.Append('\n');
            }
            return Encoding.ASCII.GetBytes(text.ToString());
        }
    }
}
