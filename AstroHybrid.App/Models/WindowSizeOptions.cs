using System;

namespace AstroHybrid.App.Models
{
    // The Window size choices of both launchers, the sizes they hand the runtime and what they save.
    // The index is saved: 0 is Automatic, 1..7 pick a height from Heights at the shape of the selected Resolution.
    public static class WindowSizeOptions
    {
        public const int Automatic = 0;
        public const string AutomaticLabel = "Automatic (fit to screen)";
        public const string Description =
            "The game window's size in pixels in Windowed mode. The picture keeps its aspect ratio and fits within the available desktop area.";

        public const string WidthVariable = "KYTY_GPU_WINDOW_WIDTH";
        public const string HeightVariable = "KYTY_GPU_WINDOW_HEIGHT";

        public static readonly int[] Heights = { 360, 540, 720, 900, 1080, 1440, 2160 };

        public static int Count => Heights.Length + 1;

        public static int Normalize(int index) => index < 0 || index >= Count ? Automatic : index;

        // 16, 21 or 32: the family of a Resolution preset.
        public static int AspectOf(int width, int height)
        {
            if (width <= 0 || height <= 0) return 16;
            double ratio = (double)width / height;
            return ratio > 3.0 ? 32 : ratio > 2.0 ? 21 : 16;
        }

        // The picture inside an output: the output itself, or a 16:9 picture as wide as it when the output is taller.
        // The game draws 16:9, and only its ultrawide executables fill another shape, so a 1920 x 1200 output shows
        // 1920 x 1080 between two bars. Handing the renderer 1920 x 1200 as the picture would stretch the game by 11%.
        // Sizes within 1% of 16:9 (1360 x 768) are left alone.
        public static void PictureSize(int outputWidth, int outputHeight, out int width, out int height)
        {
            width = outputWidth;
            height = outputHeight;
            if (outputWidth > 0 && outputHeight > 0 && outputHeight * 1600L > outputWidth * 909L)
                height = (int)((outputWidth * 9L + 8) / 16);
        }

        public static bool HasBars(int outputWidth, int outputHeight)
        {
            PictureSize(outputWidth, outputHeight, out _, out int height);
            return height != outputHeight;
        }

        // The note under Window size, with the picture's size when the Resolution is taller than the game's 16:9.
        public static string Note(int resolutionWidth, int resolutionHeight)
        {
            if (!HasBars(resolutionWidth, resolutionHeight)) return Description;
            PictureSize(resolutionWidth, resolutionHeight, out int width, out int height);
            return Description + " The game draws 16:9: at " + resolutionWidth + " x " + resolutionHeight + " it shows " +
                width + " x " + height + " with a bar above and below.";
        }

        // The choice's height, and the width that gives the Resolution's shape (16:9 for an unusable Resolution).
        public static void SizeFor(int index, int resolutionWidth, int resolutionHeight, out int width, out int height)
        {
            height = Heights[Math.Max(0, Math.Min(Heights.Length - 1, index - 1))];
            if (resolutionWidth <= 0 || resolutionHeight <= 0)
            {
                resolutionWidth = 16;
                resolutionHeight = 9;
            }
            width = (int)(((long)height * resolutionWidth * 2 + resolutionHeight) / (2L * resolutionHeight));
        }

        public static string Label(int index, int resolutionWidth, int resolutionHeight)
        {
            index = Normalize(index);
            if (index == Automatic) return AutomaticLabel;
            SizeFor(index, resolutionWidth, resolutionHeight, out int width, out int height);
            int aspect = AspectOf(resolutionWidth, resolutionHeight);
            string suffix = aspect == 32 ? " (32:9)" : aspect == 21 ? " (21:9)" :
                resolutionWidth * 10L == resolutionHeight * 16L ? " (16:10)" : "";
            return width + " x " + height + suffix;
        }

        public static string[] Labels(int resolutionWidth, int resolutionHeight)
        {
            var labels = new string[Count];
            for (int i = 0; i < labels.Length; i++) labels[i] = Label(i, resolutionWidth, resolutionHeight);
            return labels;
        }

        // What the runtime gets: the requested window size, or 0 x 0 for Automatic, which gives the window the
        // picture's size. A Resolution with bars is not the picture's size, so Automatic asks for it.
        public static void RuntimeSize(int index, int resolutionWidth, int resolutionHeight, out int width, out int height)
        {
            index = Normalize(index);
            if (index == Automatic)
            {
                bool bars = HasBars(resolutionWidth, resolutionHeight);
                width = bars ? resolutionWidth : 0;
                height = bars ? resolutionHeight : 0;
                return;
            }
            SizeFor(index, resolutionWidth, resolutionHeight, out width, out height);
        }
    }
}
