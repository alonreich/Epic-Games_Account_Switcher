using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_Client
{
    internal static class ThemeManager
    {
        private enum Role { Window, Text, Highlight, HighlightText, Gray, Overlay }

        private static readonly Dictionary<string, Role> Roles = new Dictionary<string, Role>
        {
            { "HeaderbarBackground", Role.Window }, { "MainBackground", Role.Window }, { "BtnBackground", Role.Window },
            { "BtnBackgroundHover", Role.Window }, { "BtnBackgroundActive", Role.Window }, { "MinBackground", Role.Window },
            { "CardBackground", Role.Window }, { "CardHoverBackground", Role.Window }, { "DialogBottomBackground", Role.Window },
            { "WarningHoverBackground", Role.Window }, { "WarningPressedBackground", Role.Window },
            { "ArrowLabelBackground", Role.Window },
            { "OverlayBackground", Role.Overlay },

            { "BtnForeground", Role.Text }, { "PrimaryTextForeground", Role.Text }, { "SubTextForeground", Role.Text },
            { "AccentTextForeground", Role.Text }, { "WarningForeground", Role.Text }, { "BtnBorder", Role.Text },
            { "InputBorder", Role.Text }, { "ScrollThumbBrush", Role.Text }, { "AttentionForeground", Role.Text },
            { "ActiveIndicatorInactive", Role.Gray }, { "InputTextHint", Role.Gray },

            { "IconFill", Role.Highlight }, { "BtnBorderHover", Role.Highlight }, { "CardActiveBorder", Role.Highlight },
            { "ActiveIndicatorActive", Role.Highlight }, { "SuccessBackground", Role.Highlight }, { "FocusRingBrush", Role.Highlight },
            { "ScrollThumbHoverBrush", Role.Highlight }, { "MinBackgroundHover", Role.Highlight }, { "MinBackgroundActive", Role.Highlight },
            { "CloseBackgroundHover", Role.Highlight }, { "CloseBackgroundActive", Role.Highlight }, { "ArrowBrush", Role.Highlight },

            { "OnAccentForeground", Role.HighlightText }, { "ChromeHoverForeground", Role.HighlightText }
        };

        private static readonly Dictionary<string, object> Originals = new Dictionary<string, object>();
        private static bool _forced;
        private static bool _applied;
        private static bool _listening;

        public static bool IsHighContrast => _forced || SystemParameters.HighContrast;

        public static event Action ThemeApplied;

        public static void Initialize(bool force)
        {
            _forced = force;
            Apply();
            if (_listening) return;
            _listening = true;
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        }

        private static void OnSystemParametersChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SystemParameters.HighContrast)) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(Apply), DispatcherPriority.Normal);
        }

        private static void Apply()
        {
            var resources = Application.Current?.Resources;
            if (resources == null) return;
            try
            {
                if (IsHighContrast)
                {
                    foreach (var pair in Roles)
                    {
                        if (!Originals.ContainsKey(pair.Key))
                        {
                            if (!resources.Contains(pair.Key)) continue;
                            Originals[pair.Key] = resources[pair.Key];
                        }
                        resources[pair.Key] = BrushFor(pair.Value);
                    }
                    _applied = true;
                    ThemeApplied?.Invoke();
                }
                else if (_applied)
                {
                    foreach (var pair in Originals) resources[pair.Key] = pair.Value;
                    _applied = false;
                    ThemeApplied?.Invoke();
                }
            }
            catch (Exception ex) { Globals.WriteToLog("[THEME] Could not apply the contrast theme colours", ex); }
        }

        private static Brush BrushFor(Role role)
        {
            Color color;
            switch (role)
            {
                case Role.Text: color = SystemColors.WindowTextColor; break;
                case Role.Highlight: color = SystemColors.HighlightColor; break;
                case Role.HighlightText: color = SystemColors.HighlightTextColor; break;
                case Role.Gray: color = SystemColors.GrayTextColor; break;
                case Role.Overlay: color = SystemColors.WindowColor; color.A = 0xE6; break;
                default: color = SystemColors.WindowColor; break;
            }
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
