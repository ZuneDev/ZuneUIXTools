using System;
using System.IO;
using Microsoft.Iris.Debug.SourceMap;

namespace Microsoft.Iris.DecompXml;

internal class IrisTextWriter : StringWriter
{
    private uint _currentLineIndex, _currentColumnIndex;

    public PositionRecord Position => new(_currentLineIndex, _currentColumnIndex);

    public override void Write(char[] buffer, int index, int count)
    {
        UpdatePosition(buffer.AsSpan(index, count));
        base.Write(buffer, index, count);
    }

    public override void Write(string value)
    {
        if (value is not null)
            UpdatePosition(value.AsSpan());

        base.Write(value);
    }

#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1_OR_GREATER
    public override void Write(ReadOnlySpan<char> buffer)
    {
        UpdatePosition(buffer);
        base.Write(buffer);
    }
#endif

    private void UpdatePosition(ReadOnlySpan<char> buffer)
    {
        int lastNewLineIndex = 0;
        for (int c = 0; c < buffer.Length;)
        {
            if (!IsAtNewLine(buffer, c))
            {
                ++c;
                continue;
            }

            c += NewLine.Length;
            IncrementLine();
            lastNewLineIndex = c;
        }

        var newColumnIndex = _currentColumnIndex + buffer.Length - lastNewLineIndex;
        _currentColumnIndex = (uint)newColumnIndex;
    }

    private bool IsAtNewLine(ReadOnlySpan<char> buffer, int index)
    {
        for (int n = 0; n < NewLine.Length; ++n)
        {
            var b = n + index;
            if (b >= buffer.Length)
                return false;

            var nch = NewLine[n];
            var bch = buffer[b];
            if (nch != bch)
                return false;
        }

        return true;
    }

    private void IncrementLine()
    {
        ++_currentLineIndex;
        _currentColumnIndex = 0;
    }
}
