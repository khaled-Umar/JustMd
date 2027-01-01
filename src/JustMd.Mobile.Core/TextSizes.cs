using System;
using System.Collections.Generic;
using System.Linq;
using JustMd.Core.Settings;

namespace JustMd.Mobile.Core
{
    /// <summary>The text sizes the app offers, as values of <see cref="AppSettings.Zoom"/>.</summary>
    public static class TextSizes
    {
        /// <summary>Smallest first. Mirrored in the page.</summary>
        public static IReadOnlyList<double> Steps { get; } = new[] { 0.85, 1, 1.15, 1.3, 1.5, 1.75 };

        /// <summary>The step nearest to <paramref name="zoom"/>; the normal size for a value that makes no sense.</summary>
        public static double Snap(double zoom)
        {
            double valid = AppSettings.ClampZoom(zoom);
            return Steps.MinBy(step => Math.Abs(step - valid));
        }
    }
}
