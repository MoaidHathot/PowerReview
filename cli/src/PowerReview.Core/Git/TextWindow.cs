using System.Buffers;
using System.Text;

namespace PowerReview.Core.Git;

internal sealed record LineRange(int Offset, int? Limit, bool IncludeTrailingEmpty = false);

internal sealed record TextWindow(List<string> Lines, int Total, bool Binary)
{
    // Consume the entire frame (size/binary checks and total lines) but retain
    // only the requested range, even if an excluded line is very long.
    internal static async Task<TextWindow> ReadAsync(TextReader reader, LineRange range, int maxChars, CancellationToken ct)
    {
        var lines = new List<string>();
        var current = new StringBuilder();
        int total = 0;
        bool binary = false, cr = false, partial = false;
        bool Selected() => total >= range.Offset - 1 && lines.Count < (range.Limit ?? int.MaxValue);
        void Finish()
        {
            if (Selected()) lines.Add(current.ToString());
            current.Clear();
            total++;
            partial = false;
        }

        var buffer = ArrayPool<char>.Shared.Rent(8192);
        try
        {
            long size = 0;
            int n;
            while ((n = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if ((size += n) > maxChars) throw GitObjectReader.TooLarge(maxChars);
                for (int i = 0; i < n; i++)
                {
                    var ch = buffer[i];
                    var skip = cr && ch == '\n';
                    cr = ch == '\r';
                    if (skip) continue;
                    if (ch is '\r' or '\n' or '\f' or '\u0085' or '\u2028' or '\u2029') Finish();
                    else
                    {
                        partial = true;
                        binary |= ch == '\0';
                        if (Selected()) current.Append(ch);
                    }
                }
            }
            if (partial || range.IncludeTrailingEmpty) Finish();
            return new(lines, total, binary);
        }
        finally { ArrayPool<char>.Shared.Return(buffer); }
    }
}
