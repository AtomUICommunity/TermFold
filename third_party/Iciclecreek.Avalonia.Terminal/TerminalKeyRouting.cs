using System.Collections.Generic;
using Avalonia.Input;

namespace Iciclecreek.Terminal
{
    /// <summary>What a copy key does, given what is selected.</summary>
    internal enum CopyKeyAction
    {
        /// <summary>Not a copy key, or Ctrl+C with nothing selected: the program gets it.</summary>
        PassThrough,
        /// <summary>Copy, then clear the selection so the next press interrupts.</summary>
        CopyAndClear,
        CopyAndKeep,
        /// <summary>Only blanks are selected: drop the selection and leave the clipboard alone.</summary>
        ClearOnly,
        /// <summary>A pure copy key with nothing to copy. It must not reach the program.</summary>
        Swallow,
    }

    internal static class CopyKeyRouting
    {
        public static CopyKeyAction Decide(bool copyOrInterrupt, bool copy, bool hasSelection, bool blankSelection)
        {
            // Checked first: with both commands on one key, interrupting has to stay possible.
            if (copyOrInterrupt)
                return !hasSelection ? CopyKeyAction.PassThrough
                    : blankSelection ? CopyKeyAction.ClearOnly
                    : CopyKeyAction.CopyAndClear;
            if (copy)
                return hasSelection ? CopyKeyAction.CopyAndKeep : CopyKeyAction.Swallow;
            return CopyKeyAction.PassThrough;
        }
    }

    /// <summary>
    /// Keys whose key-down has been seen and whose key-up has not. The logical key can change while a key is
    /// held (Shift with the keypad, a layout switch), so a known physical key is what identifies it.
    /// </summary>
    internal sealed class HeldKeySet
    {
        private readonly HashSet<(PhysicalKey Physical, Key Logical)> _keys = new();

        private static (PhysicalKey, Key) Identity(PhysicalKey physical, Key logical) =>
            physical != PhysicalKey.None ? (physical, Key.None) : (PhysicalKey.None, logical);

        public bool Add(PhysicalKey physical, Key logical) => _keys.Add(Identity(physical, logical));
        public bool Contains(PhysicalKey physical, Key logical) => _keys.Contains(Identity(physical, logical));
        public bool Remove(PhysicalKey physical, Key logical) => _keys.Remove(Identity(physical, logical));
        public void Clear() => _keys.Clear();
    }
}
