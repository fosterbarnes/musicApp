using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace musicApp.Hotkey
{
    public class LocalHotkeys
    {
        private readonly MainWindow _mainWindow;
        private Dictionary<ShortcutGesture, ShortcutAction> _lookup = new();

        public LocalHotkeys(MainWindow mainWindow)
        {
            _mainWindow = mainWindow;
            _mainWindow.PreviewKeyDown += MainWindow_PreviewKeyDown;
            Reload();
        }

        public void Reload()
        {
            var prefs = PreferencesManager.Instance.LoadPreferencesSync();
            PreferencesManager.EnsureInitialized(prefs);
            _lookup = ShortcutCatalog.BuildLookup(prefs.Shortcuts.Bindings);
        }

        /// <summary>Runs the shortcuts <paramref name="allowed"/> accepts while <paramref name="window"/> has focus.</summary>
        public void Attach(Window window, Func<ShortcutAction, bool> allowed)
        {
            KeyEventHandler handler = (sender, e) => HandleKey(e, allowed);
            window.PreviewKeyDown += handler;
            window.Closed += (_, _) => window.PreviewKeyDown -= handler;
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e) => HandleKey(e, _ => true);

        private void HandleKey(KeyEventArgs e, Func<ShortcutAction, bool> allowed)
        {
            // Leave typing and slider keys alone
            if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is Slider)
                return;

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!_lookup.TryGetValue(new ShortcutGesture(key, Keyboard.Modifiers), out var action) || !allowed(action))
                return;

            // Held keys only repeat for volume and queue moves
            if (e.IsRepeat && !ShortcutCatalog.Get(action).AllowRepeat)
                return;

            e.Handled = _mainWindow.RunShortcut(action);
        }
    }
}
