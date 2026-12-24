using System.Text;

namespace Iciclecreek.Terminal
{
    /// <summary>Makes clipboard text safe to send as typed input.</summary>
    internal static class TerminalPasteText
    {
        /// <summary>
        /// Drops C0, DEL and C1 control characters except tab, LF and CR. ESC and U+009B (the 8-bit CSI) could
        /// otherwise close a bracketed paste early, and what follows would arrive as keystrokes.
        /// </summary>
        public static string Sanitize(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return "";

            StringBuilder? kept = null;
            for (var i = 0; i < text.Length; i++)
            {
                if (IsDropped(text[i]))
                    kept ??= new StringBuilder(text.Length).Append(text, 0, i);
                else
                    kept?.Append(text[i]);
            }
            return kept?.ToString() ?? text;
        }

        private static bool IsDropped(char c) =>
            c is not ('\t' or '\n' or '\r') && (c < '\u0020' || c is >= '\u007f' and <= '\u009f');
    }
}
