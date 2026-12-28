using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Sideplay
{
    // What the phone list shows beside its rows. The window binds to these names.
    internal sealed class PickerLook
    {
        public string Text { get; }
        public bool Connected { get; }
        internal PickerLook(string text, bool connected) { Text = text; Connected = connected; }
        public override bool Equals(object other) => other is PickerLook look && look.Text == Text && look.Connected == Connected;
        public override int GetHashCode() => Text.GetHashCode();
    }

    internal static class Picker
    {
        // A closed list only opens. The wheel, arrows and letters never change the choice by accident.
        internal static void Steady(ComboBox box)
        {
            box.IsTextSearchEnabled = false;
            box.PreviewMouseWheel += (s, e) =>
            {
                if (box.IsDropDownOpen) return;
                e.Handled = true;
                // The page behind can still scroll.
                (box.Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                    { RoutedEvent = UIElement.MouseWheelEvent, Source = box });
            };
            box.PreviewKeyDown += (s, e) =>
            {
                if (!box.IsDropDownOpen) e.Handled = Closed(box, e.Key);
            };
        }

        // True when the key was used.
        internal static bool Closed(ComboBox box, Key key)
        {
            switch (key)
            {
                case Key.Up: case Key.Down: case Key.Space: case Key.Enter:
                    box.IsDropDownOpen = true;
                    return true;
                case Key.Left: case Key.Right: case Key.Home: case Key.End: case Key.PageUp: case Key.PageDown:
                    return true;
                default:
                    return false;
            }
        }
    }
}
