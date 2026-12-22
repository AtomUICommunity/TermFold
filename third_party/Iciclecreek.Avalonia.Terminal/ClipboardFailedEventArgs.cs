using System;

namespace Iciclecreek.Terminal
{
    /// <summary>
    /// The clipboard operation that failed.
    /// </summary>
    public enum ClipboardOperation
    {
        /// <summary>The user copying the selection.</summary>
        Copy,

        /// <summary>The user copying the selection and removing it from the shell's input.</summary>
        Cut,

        /// <summary>The user pasting into the terminal.</summary>
        Paste,

        /// <summary>The running program writing to the clipboard (OSC 52 or Kitty OSC 5522).</summary>
        ProgramWrite,

        /// <summary>The running program reading the clipboard (OSC 52 or Kitty OSC 5522).</summary>
        ProgramRead,
    }

    /// <summary>
    /// How long one access to the system clipboard took. Carries no clipboard content.
    /// </summary>
    public class ClipboardTimedEventArgs : EventArgs
    {
        /// <summary>Gets the operation the access was for.</summary>
        public ClipboardOperation Operation { get; }

        /// <summary>Gets how long the clipboard took to answer.</summary>
        public TimeSpan Elapsed { get; }

        /// <summary>Gets whether the access threw.</summary>
        public bool Failed { get; }

        /// <summary>Initializes a new instance of the <see cref="ClipboardTimedEventArgs"/> class.</summary>
        public ClipboardTimedEventArgs(ClipboardOperation operation, TimeSpan elapsed, bool failed)
        {
            Operation = operation;
            Elapsed = elapsed;
            Failed = failed;
        }
    }

    /// <summary>
    /// Provides data for the event raised when a clipboard operation with no caller to throw to failed.
    /// </summary>
    public class ClipboardFailedEventArgs : EventArgs
    {
        /// <summary>
        /// Gets the operation that failed.
        /// </summary>
        public ClipboardOperation Operation { get; }

        /// <summary>
        /// Gets what it failed with. On Windows this is usually a COMException, because another process
        /// had the clipboard open. Its message is free to quote the text involved, so think before logging it.
        /// </summary>
        public Exception Exception { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ClipboardFailedEventArgs"/> class.
        /// </summary>
        /// <param name="operation">The operation that failed.</param>
        /// <param name="exception">What it failed with.</param>
        public ClipboardFailedEventArgs(ClipboardOperation operation, Exception exception)
        {
            Operation = operation;
            Exception = exception;
        }
    }
}
