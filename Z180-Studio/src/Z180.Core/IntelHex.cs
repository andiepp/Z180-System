using System.Globalization;
using System.Text;

namespace Z180.Core;

/// <summary>Intel HEX reading (record types 00, 01, 02, 04) and writing (00, 01).</summary>
public static class IntelHex
{
    public sealed record Segment(int Address, byte[] Data);

    /// <summary>Data records merged into contiguous segments, in file order.</summary>
    public static List<Segment> Parse(string text)
    {
        var segments = new List<Segment>();
        int upper = 0;
        int currentStart = -1;
        var current = new List<byte>();
        int lineNo = 0;

        void Flush()
        {
            if (current.Count > 0) segments.Add(new Segment(currentStart, current.ToArray()));
            current.Clear();
            currentStart = -1;
        }

        foreach (string raw in text.Split('\n'))
        {
            lineNo++;
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line[0] != ':') throw new FormatException($"Line {lineNo}: record does not start with ':'");
            byte[] rec = Convert.FromHexString(line.AsSpan(1));
            if (rec.Length < 5 || rec.Length != rec[0] + 5) throw new FormatException($"Line {lineNo}: wrong record length");
            byte sum = 0;
            foreach (byte b in rec) sum += b;
            if (sum != 0) throw new FormatException($"Line {lineNo}: checksum error");
            int count = rec[0];
            int offset = rec[1] << 8 | rec[2];
            switch (rec[3])
            {
                case 0x00:
                    int address = upper + offset;
                    if (currentStart < 0 || currentStart + current.Count != address)
                    {
                        Flush();
                        currentStart = address;
                    }
                    current.AddRange(rec.AsSpan(4, count).ToArray());
                    break;
                case 0x01:
                    Flush();
                    return segments;
                case 0x02:
                    upper = (rec[4] << 8 | rec[5]) << 4;
                    break;
                case 0x04:
                    upper = (rec[4] << 8 | rec[5]) << 16;
                    break;
            }
        }
        Flush();
        return segments;
    }

    /// <summary>Writes data as 16-byte type 00 records and an end record (16-bit addresses).</summary>
    public static string Write(IEnumerable<Segment> segments, int bytesPerRecord = 16)
    {
        var sb = new StringBuilder();
        foreach (var seg in segments)
        {
            for (int i = 0; i < seg.Data.Length; i += bytesPerRecord)
            {
                int n = Math.Min(bytesPerRecord, seg.Data.Length - i);
                int a = (seg.Address + i) & 0xFFFF;
                byte sum = (byte)(n + (a >> 8) + a);
                sb.Append(':').Append(n.ToString("X2")).Append(a.ToString("X4")).Append("00");
                for (int k = 0; k < n; k++)
                {
                    byte b = seg.Data[i + k];
                    sum += b;
                    sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
                sb.Append(((byte)-sum).ToString("X2")).Append("\r\n");
            }
        }
        sb.Append(":00000001FF\r\n");
        return sb.ToString();
    }
}
