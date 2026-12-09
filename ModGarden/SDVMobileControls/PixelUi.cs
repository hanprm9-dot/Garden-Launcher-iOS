using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

namespace SDVMobileControls
{
    internal enum PixelRole
    {
        Neutral = 0,
        Active = 1,
        Tool = 2,
        Action = 3,
        Special = 4,
        CustomKey = 5,
        Warn = 6
    }

    /// <summary>
    /// Crisp, low-distraction Stardew Valley 16-bit Pixel-Art renderer for all in-game controls.
    /// Uses notched pixel corners, warm muted wood/parchment tones, and controlled translucency
    /// so touch controls feel native to Stardew Valley without pulling attention away from gameplay.
    /// </summary>
    internal static class PixelUi
    {
        public static float GlobalOpacity { get; set; } = 1.0f;

        // v2.0.3 Self-Made Custom HUD & PC Key Theme State (100% independent of Game1.mouseCursors!)
        // Style: 0 = 16-bit Self-Drawn Pixel Art, 1 = Modern Smooth Rounded Glass (9-slice)
        public static int HudStyle { get; set; } = 0;
        public static Color HudColor { get; set; } = new Color(107, 68, 35); // Warm Stardew Wood (#6B4423)
        public static float HudOpacity { get; set; } = 0.90f;

        public static int PcKeyStyle { get; set; } = 0;
        public static Color PcKeyColor { get; set; } = new Color(105, 59, 158); // Amethyst (#693B9E)
        public static float PcKeyOpacity { get; set; } = 0.90f;

        private static Texture2D _pxCircleFill;
        private static Texture2D _pxCircleRing;
        private static Texture2D _pxJoyTicks;
        private static Texture2D _smoothFill9;
        private static Texture2D _smoothBorder9;
        private const int SmoothTexSz = 32;
        private const int SmoothCornerPx = 11;

        public static int Step(int vpH) => Math.Max(2, vpH / 380);

        public static void EnsureSmooth9SliceTextures(GraphicsDevice gd)
        {
            if (gd == null) return;
            if (_smoothFill9 != null && !_smoothFill9.IsDisposed && _smoothBorder9 != null && !_smoothBorder9.IsDisposed) return;

            const int sz = SmoothTexSz;
            const float radius = 9.2f;
            const float half = (sz - 1) * 0.5f;
            const float boxHalf = half - radius - 0.5f;
            const float borderW = 1.75f;

            var fillData = new Color[sz * sz];
            var borderData = new Color[sz * sz];

            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float dx = Math.Abs(x - half) - boxHalf;
                    float dy = Math.Abs(y - half) - boxHalf;
                    float ox = Math.Max(dx, 0f);
                    float oy = Math.Max(dy, 0f);
                    float outside = (float)Math.Sqrt(ox * ox + oy * oy);
                    float inside = Math.Min(Math.Max(dx, dy), 0f);
                    float sd = outside + inside - radius; // < 0 inside, > 0 outside

                    float fillA = Math.Clamp(0.55f - sd * 0.85f, 0f, 1f);
                    float innerA = Math.Clamp(0.55f - (sd + borderW) * 0.85f, 0f, 1f);
                    float ringA = Math.Clamp(fillA - innerA, 0f, 1f);

                    int idx = y * sz + x;
                    fillData[idx] = fillA > 0.002f ? (Color.White * fillA) : Color.Transparent;
                    borderData[idx] = ringA > 0.002f ? (Color.White * ringA) : Color.Transparent;
                }
            }

            _smoothFill9 = new Texture2D(gd, sz, sz);
            _smoothFill9.SetData(fillData);
            _smoothBorder9 = new Texture2D(gd, sz, sz);
            _smoothBorder9.SetData(borderData);
        }

        private static void Draw9Slice(SpriteBatch sb, Texture2D tex, Rectangle dst, int cSrc, Color col)
        {
            if (sb == null || tex == null || dst.Width <= 0 || dst.Height <= 0) return;
            int w = tex.Width;
            int h = tex.Height;
            int cDst = Math.Min(cSrc, Math.Min(dst.Width / 2, dst.Height / 2));
            if (cDst <= 0)
            {
                sb.Draw(tex, dst, col);
                return;
            }
            int midSrcW = w - cSrc * 2;
            int midSrcH = h - cSrc * 2;
            int midDstW = dst.Width - cDst * 2;
            int midDstH = dst.Height - cDst * 2;

            // 4 corners
            sb.Draw(tex, new Rectangle(dst.X, dst.Y, cDst, cDst), new Rectangle(0, 0, cSrc, cSrc), col);
            sb.Draw(tex, new Rectangle(dst.Right - cDst, dst.Y, cDst, cDst), new Rectangle(w - cSrc, 0, cSrc, cSrc), col);
            sb.Draw(tex, new Rectangle(dst.X, dst.Bottom - cDst, cDst, cDst), new Rectangle(0, h - cSrc, cSrc, cSrc), col);
            sb.Draw(tex, new Rectangle(dst.Right - cDst, dst.Bottom - cDst, cDst, cDst), new Rectangle(w - cSrc, h - cSrc, cSrc, cSrc), col);

            // 4 edges
            if (midDstW > 0)
            {
                sb.Draw(tex, new Rectangle(dst.X + cDst, dst.Y, midDstW, cDst), new Rectangle(cSrc, 0, midSrcW, cSrc), col);
                sb.Draw(tex, new Rectangle(dst.X + cDst, dst.Bottom - cDst, midDstW, cDst), new Rectangle(cSrc, h - cSrc, midSrcW, cSrc), col);
            }
            if (midDstH > 0)
            {
                sb.Draw(tex, new Rectangle(dst.X, dst.Y + cDst, cDst, midDstH), new Rectangle(0, cSrc, cSrc, midSrcH), col);
                sb.Draw(tex, new Rectangle(dst.Right - cDst, dst.Y + cDst, cDst, midDstH), new Rectangle(w - cSrc, cSrc, cSrc, midSrcH), col);
            }
            // Center
            if (midDstW > 0 && midDstH > 0)
            {
                sb.Draw(tex, new Rectangle(dst.X + cDst, dst.Y + cDst, midDstW, midDstH), new Rectangle(cSrc, cSrc, midSrcW, midSrcH), col);
            }
        }

        private static Color ShiftBrightness(Color c, float mul, int add = 0)
        {
            return new Color(
                Math.Clamp((int)Math.Round(c.R * mul) + add, 0, 255),
                Math.Clamp((int)Math.Round(c.G * mul) + add, 0, 255),
                Math.Clamp((int)Math.Round(c.B * mul) + add, 0, 255),
                255);
        }

        private static Color BlendRgb(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return new Color(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t),
                255);
        }

        private static float Luminance(Color c) => 0.299f * c.R + 0.587f * c.G + 0.114f * c.B;

        public static void EnsurePixelCircleTextures(GraphicsDevice gd)
        {
            if (gd == null) return;
            if (_pxCircleFill != null && !_pxCircleFill.IsDisposed) return;

            // Crisp 24x24 pixel-art medallion (hard 1-bit pixel steps -> authentic retro silhouette!)
            const int sz = 24;
            float c = (sz - 1) * 0.5f;
            float outerR = sz * 0.5f - 0.35f;
            float innerR = outerR - 1.65f;

            var fill = new Color[sz * sz];
            var ring = new Color[sz * sz];
            var ticks = new Color[sz * sz];

            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float dx = x - c;
                    float dy = y - c;
                    float d = (float)Math.Sqrt(dx * dx + dy * dy);
                    int idx = y * sz + x;

                    bool inside = d <= outerR;
                    bool onBorder = inside && d >= innerR;

                    fill[idx] = inside ? Color.White : Color.Transparent;
                    ring[idx] = onBorder ? Color.White : Color.Transparent;

                    // Subtle cardinal pixel pips (N/S/E/W) for joystick direction orientation
                    bool isTick =
                        ((x == 11 || x == 12) && (y == 3 || y == 4 || y == sz - 4 || y == sz - 5)) ||
                        ((y == 11 || y == 12) && (x == 3 || x == 4 || x == sz - 4 || x == sz - 5));
                    ticks[idx] = isTick ? Color.White : Color.Transparent;
                }
            }

            _pxCircleFill = new Texture2D(gd, sz, sz);
            _pxCircleFill.SetData(fill);

            _pxCircleRing = new Texture2D(gd, sz, sz);
            _pxCircleRing.SetData(ring);

            _pxJoyTicks = new Texture2D(gd, sz, sz);
            _pxJoyTicks.SetData(ticks);
        }

        private static readonly Rectangle NativeDialogBoxSrc = new Rectangle(0, 256, 60, 60);
        private static readonly Rectangle NativeSubBoxSrc = new Rectangle(384, 396, 15, 15);
        private static readonly Rectangle NativeButtonSrc = new Rectangle(432, 439, 9, 9);
        private static readonly Rectangle NativeCloseXSrc = new Rectangle(337, 494, 12, 12);

        /// <summary>
        /// v2.0.3 Self-Made Custom UI Pill Renderer (100% independent of Game1.mouseCursors!).
        /// Supports two modes — Pixel (16-bit notched bevel) and Smooth/Normal (modern anti-aliased 9-slice glass) —
        /// with full realtime customization of color, opacity, and scale for both Top Utility HUD & Custom PC Keys.
        /// </summary>
        public static void DrawPixelPill(
            SpriteBatch sb,
            Texture2D pixel,
            PadBridge bridge,
            Rectangle r,
            string label,
            PixelRole role,
            bool pressed,
            int vpH,
            int fontSizeOverride = -1,
            float alphaScale = 1.0f)
        {
            if (sb == null || pixel == null || r.Width < 8 || r.Height < 8)
                return;

            bool isPcKey = (role == PixelRole.CustomKey);
            int style = isPcKey ? PcKeyStyle : HudStyle;
            Color baseCol = isPcKey ? PcKeyColor : HudColor;
            float themeOpacity = isPcKey ? PcKeyOpacity : HudOpacity;

            // Blend semantic state accents gently onto user's chosen color so active/warn/special states stay crystal clear
            if (role == PixelRole.Warn)
            {
                baseCol = pressed ? new Color(235, 118, 42) : new Color(198, 56, 36);
            }
            else if (role == PixelRole.Special)
            {
                baseCol = BlendRgb(baseCol, new Color(192, 54, 48), pressed ? 0.72f : 0.56f);
            }
            else if (role == PixelRole.Action)
            {
                baseCol = BlendRgb(baseCol, new Color(48, 152, 78), pressed ? 0.65f : 0.45f);
            }
            else if (role == PixelRole.Tool)
            {
                baseCol = BlendRgb(baseCol, new Color(196, 134, 42), pressed ? 0.58f : 0.36f);
            }
            else if (role == PixelRole.Active || pressed)
            {
                float luma0 = Luminance(baseCol);
                baseCol = (luma0 > 180f)
                    ? BlendRgb(baseCol, new Color(255, 224, 132), 0.38f)
                    : ShiftBrightness(baseCol, 1.26f, 18);
            }

            float finalAlpha = Math.Clamp(alphaScale * themeOpacity, 0.14f, 1.0f);
            bool lightSurface = Luminance(baseCol) > 168f;
            int px = Step(vpH);
            if (r.Width < px * 6 || r.Height < px * 6)
                px = Math.Max(1, Math.Min(r.Width, r.Height) / 6);

            if (style == 1)
            {
                // ---- MODERN SMOOTH / NORMAL MODE (Anti-Aliased 9-Slice Rounded Glass) ----
                EnsureSmooth9SliceTextures(sb.GraphicsDevice);
                int cDst = Math.Clamp(Math.Min(r.Width, r.Height) / 3, 5, SmoothCornerPx);

                if (_smoothFill9 != null && _smoothBorder9 != null)
                {
                    // Soft elevation shadow
                    var shR = new Rectangle(r.X, r.Y + Math.Max(1, px), r.Width, r.Height);
                    Draw9Slice(sb, _smoothFill9, shR, SmoothCornerPx, Color.Black * (0.24f * finalAlpha));

                    // Frosted fill surface
                    Draw9Slice(sb, _smoothFill9, r, SmoothCornerPx, baseCol * (0.86f * finalAlpha));

                    // Subtle top specular glass band
                    int sheenH = Math.Max(2, (r.Height - 4) / 2);
                    int sheenInset = Math.Max(3, cDst / 2);
                    if (r.Width > sheenInset * 2 + 2)
                    {
                        Color sheenCol = lightSurface
                            ? (Color.White * (0.28f * finalAlpha))
                            : (Color.White * (0.13f * finalAlpha));
                        sb.Draw(pixel, new Rectangle(r.X + sheenInset, r.Y + 2, r.Width - sheenInset * 2, sheenH), sheenCol);
                    }

                    // Crisp anti-aliased hairline rim (bright gold-white highlight when active/pressed)
                    Color rimCol = (pressed || role == PixelRole.Active)
                        ? new Color(255, 236, 168) * Math.Clamp(finalAlpha + 0.12f, 0.35f, 1.0f)
                        : (lightSurface
                            ? new Color(36, 46, 64) * (0.30f * finalAlpha)
                            : Color.White * (0.40f * finalAlpha));
                    Draw9Slice(sb, _smoothBorder9, r, SmoothCornerPx, rimCol);
                }
                else
                {
                    sb.Draw(pixel, r, baseCol * (0.85f * finalAlpha));
                }
            }
            else
            {
                // ---- 16-BIT SELF-DRAWN PIXEL ART MODE (Notched Corners + 3D Bevel) ----
                Color outer = lightSurface
                    ? ShiftBrightness(baseCol, 0.34f)
                    : ShiftBrightness(baseCol, 0.28f);
                Color hi = lightSurface
                    ? Color.White
                    : ShiftBrightness(baseCol, 1.48f, 34);
                Color lo = ShiftBrightness(baseCol, 0.56f);

                if (pressed || role == PixelRole.Active)
                {
                    if (pressed) { Color tmp = hi; hi = lo; lo = tmp; }
                    if (role == PixelRole.Active && !pressed)
                        hi = BlendRgb(hi, new Color(255, 236, 152), 0.55f);
                }

                // Subtle pixel drop shadow under bottom edge
                sb.Draw(pixel, new Rectangle(r.X + px, r.Bottom, r.Width - px * 2, Math.Max(1, px / 2)), Color.Black * (0.28f * finalAlpha));

                // Inner fill (notched 1-pixel corners)
                sb.Draw(pixel, new Rectangle(r.X + px, r.Y + px, r.Width - px * 2, r.Height - px * 2), baseCol * (0.90f * finalAlpha));

                // Outer crisp pixel border
                float outA = Math.Clamp(finalAlpha * 0.96f, 0.22f, 1.0f);
                sb.Draw(pixel, new Rectangle(r.X + px, r.Y, r.Width - px * 2, px), outer * outA);
                sb.Draw(pixel, new Rectangle(r.X + px, r.Bottom - px, r.Width - px * 2, px), outer * outA);
                sb.Draw(pixel, new Rectangle(r.X, r.Y + px, px, r.Height - px * 2), outer * outA);
                sb.Draw(pixel, new Rectangle(r.Right - px, r.Y + px, px, r.Height - px * 2), outer * outA);

                // Inner 3D pixel bevel highlight (top/left) & shade (bottom/right)
                if (r.Width > px * 5 && r.Height > px * 5)
                {
                    float hiA = (pressed ? 0.58f : 0.72f) * finalAlpha;
                    float loA = (pressed ? 0.76f : 0.68f) * finalAlpha;
                    sb.Draw(pixel, new Rectangle(r.X + px * 2, r.Y + px, r.Width - px * 4, px), hi * hiA);
                    sb.Draw(pixel, new Rectangle(r.X + px, r.Y + px * 2, px, r.Height - px * 4), hi * hiA);
                    sb.Draw(pixel, new Rectangle(r.X + px * 2, r.Bottom - px * 2, r.Width - px * 4, px), lo * loA);
                    sb.Draw(pixel, new Rectangle(r.Right - px * 2, r.Y + px * 2, px, r.Height - px * 4), lo * loA);
                }
            }

            if (!string.IsNullOrEmpty(label))
            {
                int dy = pressed ? Math.Max(1, px / 2) : 0;
                float textAlpha = Math.Clamp(finalAlpha + 0.14f, 0.35f, 1.0f);
                Color ink = lightSurface
                    ? (new Color(26, 28, 36) * textAlpha)
                    : (new Color(252, 246, 232) * textAlpha);
                Color shCol = lightSurface
                    ? (Color.White * (0.45f * finalAlpha))
                    : (new Color(14, 10, 8) * (0.62f * finalAlpha));

                // In Smooth/Normal mode use crisp SpriteFont when available; in Pixel mode keep crisp retro pixel font!
                bool drewSmoothFont = false;
                if (style == 1)
                {
                    try
                    {
                        if (Game1.smallFont != null)
                        {
                            Vector2 rawSz = Game1.smallFont.MeasureString(label);
                            if (rawSz.X > 1f && rawSz.Y > 1f)
                            {
                                float targetH = r.Height * 0.54f;
                                float sc = targetH / rawSz.Y;
                                float maxW = Math.Max(8f, r.Width - 10f);
                                if (rawSz.X * sc > maxW)
                                    sc = maxW / rawSz.X;
                                sc = Math.Clamp(sc, 0.38f, 1.35f);
                                Vector2 scaled = rawSz * sc;
                                Vector2 pos = new Vector2(
                                    r.X + (r.Width - scaled.X) * 0.5f,
                                    r.Y + dy + (r.Height - scaled.Y) * 0.5f + 1f);
                                sb.DrawString(Game1.smallFont, label, pos + new Vector2(1f, 1f), shCol, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
                                sb.DrawString(Game1.smallFont, label, pos, ink, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
                                drewSmoothFont = true;
                            }
                        }
                    }
                    catch { }
                }

                if (!drewSmoothFont && bridge != null)
                {
                    int fs = fontSizeOverride > 0 ? fontSizeOverride : Math.Max(1, Math.Min(r.Height / 16, vpH / 310));
                    fs = Math.Max(1, fs);
                    var shadowR = new Rectangle(r.X + Math.Max(1, px / 2), r.Y + dy + Math.Max(1, px / 2), r.Width, r.Height);
                    var textR = new Rectangle(r.X, r.Y + dy, r.Width, r.Height);
                    bridge.DrawCenteredString(sb, pixel, label, shadowR, shCol, fs);
                    bridge.DrawCenteredString(sb, pixel, label, textR, ink, fs);
                }
            }
        }

        /// <summary>
        /// Draws a custom PC Key button in Rectangle (0), Square (1), or true Circle (2) shape,
        /// honoring PcKeyStyle (Pixel 16-bit vs Smooth Glass), PcKeyColor, and PcKeyOpacity.
        /// </summary>
        public static void DrawCustomKeyButton(
            SpriteBatch sb,
            Texture2D pixel,
            PadBridge bridge,
            Rectangle r,
            string label,
            int shape,
            bool pressed,
            int vpH,
            int fontSizeOverride = -1,
            float alphaScale = 1.0f)
        {
            if (sb == null || pixel == null || r.Width < 8 || r.Height < 8)
                return;

            if (shape != 2)
            {
                DrawPixelPill(sb, pixel, bridge, r, label, PixelRole.CustomKey, pressed, vpH, fontSizeOverride, alphaScale);
                return;
            }

            // Shape 2: Crisp Circular PC Key Button (1:1 circle honoring PcKeyStyle / PcKeyColor / PcKeyOpacity!)
            EnsurePixelCircleTextures(sb.GraphicsDevice);
            int style = PcKeyStyle;
            Color baseCol = PcKeyColor;
            if (pressed)
            {
                float luma0 = Luminance(baseCol);
                baseCol = (luma0 > 180f)
                    ? BlendRgb(baseCol, new Color(255, 224, 132), 0.38f)
                    : ShiftBrightness(baseCol, 1.26f, 18);
            }

            float finalAlpha = Math.Clamp(alphaScale * PcKeyOpacity, 0.14f, 1.0f);
            bool lightSurface = Luminance(baseCol) > 168f;
            int px = Step(vpH);
            if (r.Width < px * 6 || r.Height < px * 6)
                px = Math.Max(1, Math.Min(r.Width, r.Height) / 6);

            int side = Math.Min(r.Width, r.Height);
            var circR = new Rectangle(r.X + (r.Width - side) / 2, r.Y + (r.Height - side) / 2, side, side);
            var outerR = new Rectangle(circR.X - px, circR.Y - px, circR.Width + px * 2, circR.Height + px * 2);
            var shadowR = new Rectangle(circR.X, circR.Y + Math.Max(2, px), circR.Width, circR.Height);

            if (_pxCircleFill != null && _pxCircleRing != null)
            {
                Color fillCol = style == 1 ? baseCol * (0.86f * finalAlpha) : baseCol * (0.94f * finalAlpha);
                Color outerCol = ShiftBrightness(baseCol, 0.34f, -18) * (0.94f * finalAlpha);
                Color rimCol = pressed
                    ? new Color(255, 232, 138) * (0.96f * finalAlpha)
                    : ShiftBrightness(baseCol, 1.48f, 36) * (0.86f * finalAlpha);

                sb.Draw(_pxCircleFill, shadowR, new Color(12, 8, 6) * (0.34f * finalAlpha));
                sb.Draw(_pxCircleRing, outerR, outerCol);
                sb.Draw(_pxCircleFill, circR, fillCol);
                sb.Draw(_pxCircleRing, circR, rimCol);
            }

            if (!string.IsNullOrEmpty(label))
            {
                int dy = pressed ? Math.Max(1, px / 2) : 0;
                Color ink = lightSurface
                    ? (new Color(38, 22, 12) * Math.Clamp(finalAlpha * 1.12f, 0.45f, 1.0f))
                    : (new Color(255, 250, 238) * Math.Clamp(finalAlpha * 1.12f, 0.45f, 1.0f));
                Color shCol = lightSurface
                    ? (Color.White * (0.45f * finalAlpha))
                    : (new Color(14, 10, 8) * (0.62f * finalAlpha));

                bool drewSmoothFont = false;
                if (style == 1)
                {
                    try
                    {
                        if (Game1.smallFont != null)
                        {
                            Vector2 rawSz = Game1.smallFont.MeasureString(label);
                            if (rawSz.X > 1f && rawSz.Y > 1f)
                            {
                                float targetH = side * 0.44f;
                                float sc = targetH / rawSz.Y;
                                float maxW = Math.Max(8f, side * 0.72f);
                                if (rawSz.X * sc > maxW)
                                    sc = maxW / rawSz.X;
                                sc = Math.Clamp(sc, 0.36f, 1.25f);
                                Vector2 scaled = rawSz * sc;
                                Vector2 pos = new Vector2(
                                    circR.X + (circR.Width - scaled.X) * 0.5f,
                                    circR.Y + dy + (circR.Height - scaled.Y) * 0.5f + 1f);
                                sb.DrawString(Game1.smallFont, label, pos + new Vector2(1f, 1f), shCol, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
                                sb.DrawString(Game1.smallFont, label, pos, ink, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
                                drewSmoothFont = true;
                            }
                        }
                    }
                    catch { }
                }

                if (!drewSmoothFont && bridge != null)
                {
                    int fs = fontSizeOverride > 0 ? fontSizeOverride : Math.Max(1, Math.Min(side / 18, vpH / 310));
                    fs = Math.Max(1, fs);
                    var txSh = new Rectangle(circR.X + Math.Max(1, px / 2), circR.Y + dy + Math.Max(1, px / 2), circR.Width, circR.Height);
                    var txR = new Rectangle(circR.X, circR.Y + dy, circR.Width, circR.Height);
                    bridge.DrawCenteredString(sb, pixel, label, txSh, shCol, fs);
                    bridge.DrawCenteredString(sb, pixel, label, txR, ink, fs);
                }
            }
        }

        public static void DrawNativeDialogBox(SpriteBatch sb, Texture2D pixel, Rectangle r, float alpha = 1f, bool drawShadow = true, Color? tintOverride = null)
        {
            if (sb == null || r.Width < 16 || r.Height < 16) return;
            Color col = (tintOverride ?? Color.White) * Math.Clamp(alpha, 0.05f, 1f);
            try
            {
                if (Game1.menuTexture != null)
                {
                    float s = Math.Clamp(Math.Min(r.Width, r.Height) / 240f, 0.72f, 1.0f);
                    IClickableMenu.drawTextureBox(sb, Game1.menuTexture, NativeDialogBoxSrc, r.X, r.Y, r.Width, r.Height, col, s, drawShadow);
                    return;
                }
            }
            catch { }
            DrawParchmentBoxFallback(sb, pixel, r, 2, alpha);
        }

        public static void DrawNativeSubBox(SpriteBatch sb, Texture2D pixel, Rectangle r, Color tint, float alpha = 1f)
        {
            if (sb == null || r.Width < 12 || r.Height < 12) return;
            Color col = tint * Math.Clamp(alpha, 0.05f, 1f);
            try
            {
                if (Game1.mouseCursors != null)
                {
                    float s = Math.Clamp(Math.Min(r.Width, r.Height) / 30f, 2.0f, 4.0f);
                    IClickableMenu.drawTextureBox(sb, Game1.mouseCursors, NativeSubBoxSrc, r.X, r.Y, r.Width, r.Height, col, s, drawShadow: false);
                    return;
                }
            }
            catch { }
            if (pixel != null) sb.Draw(pixel, r, col * 0.25f);
        }

        public static void DrawNativeButton(SpriteBatch sb, Texture2D pixel, PadBridge bridge, Rectangle r, string text, Color tint, float fontScale, int vpH, bool drawShadow = true)
        {
            if (sb == null || r.Width < 10 || r.Height < 10) return;
            bool drewBox = false;
            try
            {
                if (Game1.mouseCursors != null)
                {
                    float s = Math.Clamp(Math.Min(r.Width, r.Height) / 14f, 2.0f, 4.0f);
                    IClickableMenu.drawTextureBox(sb, Game1.mouseCursors, NativeButtonSrc, r.X, r.Y, r.Width, r.Height, tint, s, drawShadow);
                    drewBox = true;
                }
            }
            catch { }

            if (!drewBox && pixel != null)
                DrawParchmentBoxFallback(sb, pixel, r, Step(vpH), 0.95f);

            if (string.IsNullOrEmpty(text))
                return;

            try
            {
                if (Game1.smallFont != null)
                {
                    Vector2 sz = Game1.smallFont.MeasureString(text) * fontScale;
                    if (sz.X > r.Width - 12 && sz.X > 1f)
                    {
                        float fit = (r.Width - 12f) / sz.X;
                        fontScale *= fit;
                        sz *= fit;
                    }
                    Vector2 pos = new Vector2(r.X + (r.Width - sz.X) * 0.5f, r.Y + (r.Height - sz.Y) * 0.5f + 1f);
                    Utility.drawTextWithShadow(sb, text, Game1.smallFont, pos, Game1.textColor, fontScale);
                    return;
                }
            }
            catch { }

            bridge?.DrawCenteredString(sb, pixel, text, r, Game1.textColor, Math.Max(1, vpH / 300));
        }

        public static void DrawNativeCloseX(SpriteBatch sb, Rectangle r, float alpha = 1f)
        {
            if (sb == null || r.Width < 8 || r.Height < 8) return;
            try
            {
                if (Game1.mouseCursors != null)
                {
                    sb.Draw(Game1.mouseCursors, r, NativeCloseXSrc, Color.White * Math.Clamp(alpha, 0.1f, 1f));
                }
            }
            catch { }
        }

        /// <summary>
        /// Draws a crisp stepped-pixel octagonal/round medallion button (for Visible 2-Button USE/ACT & Joystick).
        /// Low opacity idle so gameplay remains completely unobstructed.
        /// </summary>
        public static void DrawPixelMedallion(
            SpriteBatch sb,
            Texture2D pixel,
            PadBridge bridge,
            Rectangle r,
            string label,
            PixelRole role,
            bool pressed,
            int vpH)
        {
            if (sb == null || pixel == null) return;
            EnsurePixelCircleTextures(sb.GraphicsDevice);

            GetRolePalette(role, pressed, out Color fill, out Color outer, out Color hi, out _, out Color ink);
            float gOp = Math.Clamp(GlobalOpacity, 0.20f, 1.0f);
            float fillAlpha = (pressed ? 0.56f : 0.25f) * gOp;
            float ringAlpha = (pressed ? 0.82f : 0.44f) * gOp;

            // Keep idle super unobtrusive
            Color baseCol = pressed ? new Color(fill.R, fill.G, fill.B) : new Color(34, 24, 16);
            Color rimCol = pressed ? new Color(255, 224, 140) : new Color(216, 188, 144);
            if (!pressed && role == PixelRole.Tool) rimCol = new Color(224, 184, 118);
            if (!pressed && role == PixelRole.Action) rimCol = new Color(158, 214, 152);

            // Outer dark pixel outline (shifted +2px bigger)
            int px = Step(vpH);
            var outerR = new Rectangle(r.X - px, r.Y - px, r.Width + px * 2, r.Height + px * 2);
            if (_pxCircleRing != null && _pxCircleFill != null)
            {
                sb.Draw(_pxCircleFill, r, baseCol * fillAlpha);
                sb.Draw(_pxCircleRing, outerR, new Color(20, 12, 8) * (pressed ? 0.72f : 0.40f));
                sb.Draw(_pxCircleRing, r, rimCol * ringAlpha);
            }

            if (!string.IsNullOrEmpty(label) && bridge != null)
            {
                int fs = Math.Max(2, (int)(r.Width / 48f));
                var shadowR = new Rectangle(r.X + px / 2, r.Y + px / 2, r.Width, r.Height);
                bridge.DrawCenteredString(sb, pixel, label, shadowR, new Color(16, 10, 6) * (pressed ? 0.70f : 0.42f), fs);
                bridge.DrawCenteredString(sb, pixel, label, r, ink * (pressed ? 0.96f : 0.78f), fs);
            }
        }

        /// <summary>
        /// Draws a subtle Stardew pixel-art joystick ring + cardinal ticks + stepped pixel thumb knob.
        /// </summary>
        public static void DrawPixelJoystick(
            SpriteBatch sb,
            Vector2 center,
            float radius,
            Vector2 knob,
            bool active,
            int vpH,
            float opacityScale = 1.0f)
        {
            if (sb == null) return;
            EnsurePixelCircleTextures(sb.GraphicsDevice);
            if (_pxCircleFill == null || _pxCircleRing == null) return;

            int px = Step(vpH);
            int d = Math.Max(8, (int)(radius * 2f));
            var baseR = new Rectangle((int)(center.X - radius), (int)(center.Y - radius), d, d);
            var outR = new Rectangle(baseR.X - px, baseR.Y - px, baseR.Width + px * 2, baseR.Height + px * 2);

            float gOp = Math.Clamp(opacityScale * GlobalOpacity, 0.16f, 1.0f);
            float fillA = (active ? 0.30f : 0.16f) * gOp;
            float ringA = (active ? 0.56f : 0.32f) * gOp;
            float tickA = (active ? 0.48f : 0.24f) * gOp;

            sb.Draw(_pxCircleFill, baseR, new Color(34, 24, 16) * fillA);
            sb.Draw(_pxCircleRing, outR, new Color(18, 11, 7) * (ringA * 0.75f));
            sb.Draw(_pxCircleRing, baseR, new Color(224, 198, 152) * ringA);
            if (_pxJoyTicks != null)
                sb.Draw(_pxJoyTicks, baseR, new Color(246, 224, 178) * tickA);

            float kr = radius * 0.40f;
            int kd = Math.Max(6, (int)(kr * 2f));
            var knobR = new Rectangle((int)(knob.X - kr), (int)(knob.Y - kr), kd, kd);
            var knobOut = new Rectangle(knobR.X - px, knobR.Y - px, knobR.Width + px * 2, knobR.Height + px * 2);
            float knobFillA = (active ? 0.62f : 0.36f) * gOp;
            float knobRimA = (active ? 0.80f : 0.46f) * gOp;
            sb.Draw(_pxCircleFill, knobR, (active ? new Color(220, 178, 96) : new Color(214, 192, 154)) * knobFillA);
            sb.Draw(_pxCircleRing, knobOut, new Color(26, 16, 10) * (ringA * 0.85f));
            sb.Draw(_pxCircleRing, knobR, new Color(255, 236, 184) * knobRimA);
        }

        /// <summary>
        /// Draws a native Stardew dialog/parchment box using Game1.menuTexture (automatically themed by UI mods like Cat Valley UI!).
        /// </summary>
        public static void DrawParchmentBox(SpriteBatch sb, Texture2D pixel, Rectangle r, int px, float alpha = 0.94f)
        {
            if (sb == null || r.Width < 12 || r.Height < 12)
                return;

            try
            {
                if (Game1.menuTexture != null)
                {
                    float s = Math.Clamp(Math.Min(r.Width, r.Height) / 140f, 0.65f, 1.0f);
                    IClickableMenu.drawTextureBox(sb, Game1.menuTexture, NativeDialogBoxSrc, r.X, r.Y, r.Width, r.Height, Color.White * Math.Clamp(alpha, 0.05f, 1f), s, drawShadow: false);
                    return;
                }
            }
            catch { }

            DrawParchmentBoxFallback(sb, pixel, r, px, alpha);
        }

        private static void DrawParchmentBoxFallback(SpriteBatch sb, Texture2D pixel, Rectangle r, int px, float alpha)
        {
            if (sb == null || pixel == null || r.Width < px * 6 || r.Height < px * 6)
                return;

            Color bg = new Color(246, 224, 176) * alpha;
            Color woodOuter = new Color(74, 37, 17) * alpha;
            Color woodMid = new Color(176, 108, 48) * alpha;
            Color innerHi = new Color(255, 244, 214) * alpha;

            sb.Draw(pixel, new Rectangle(r.X + px, r.Y + px, r.Width - px * 2, r.Height - px * 2), bg);

            sb.Draw(pixel, new Rectangle(r.X + px, r.Y, r.Width - px * 2, px), woodOuter);
            sb.Draw(pixel, new Rectangle(r.X + px, r.Bottom - px, r.Width - px * 2, px), woodOuter);
            sb.Draw(pixel, new Rectangle(r.X, r.Y + px, px, r.Height - px * 2), woodOuter);
            sb.Draw(pixel, new Rectangle(r.Right - px, r.Y + px, px, r.Height - px * 2), woodOuter);

            var inner = new Rectangle(r.X + px, r.Y + px, r.Width - px * 2, r.Height - px * 2);
            sb.Draw(pixel, new Rectangle(inner.X, inner.Y, inner.Width, px), woodMid);
            sb.Draw(pixel, new Rectangle(inner.X, inner.Bottom - px, inner.Width, px), woodMid);
            sb.Draw(pixel, new Rectangle(inner.X, inner.Y, px, inner.Height), woodMid);
            sb.Draw(pixel, new Rectangle(inner.Right - px, inner.Y, px, inner.Height), woodMid);

            if (r.Width > px * 6 && r.Height > px * 6)
                sb.Draw(pixel, new Rectangle(r.X + px * 2, r.Y + px * 2, r.Width - px * 4, px), innerHi);
        }

        // Crisp 11x11 pixel-art smiley face for the in-game Emote button (subtle warm Stardew gold)
        private static readonly string[] SmileyRows = new[]
        {
            "   XXXXX   ",
            "  XYYYYYX  ",
            " XYYYYYYYX ",
            "XYYXYYYXYYX",
            "XYYXYYYXYYX",
            "XYYYYYYYYYX",
            "XYXYYYYYXYX",
            "XYYXYYYXYYX",
            " XYYXXXYYX ",
            "  XYYYYYX  ",
            "   XXXXX   ",
        };

        public static void DrawPixelSmileyButton(SpriteBatch sb, Texture2D pixel, Rectangle r, bool pressed, int vpH, float alphaScale = 1.0f)
        {
            if (sb == null || pixel == null || r.Width < 12 || r.Height < 12)
                return;

            DrawPixelPill(sb, pixel, null, r, null, pressed ? PixelRole.Active : PixelRole.Neutral, pressed, vpH, -1, alphaScale);

            int dim = Math.Min(r.Width, r.Height);
            int cell = Math.Max(1, (dim - Math.Max(8, dim / 4)) / 11);
            int iconSz = cell * 11;
            int ox = r.X + (r.Width - iconSz) / 2;
            int oy = r.Y + (r.Height - iconSz) / 2 + (pressed ? 1 : 0);

            float finalA = Math.Clamp(alphaScale * HudOpacity, 0.18f, 1.0f);
            Color outline = new Color(46, 26, 10) * (0.94f * finalA);
            Color face = (pressed ? new Color(255, 224, 96) : new Color(250, 214, 102)) * (0.94f * finalA);

            for (int y = 0; y < 11; y++)
            {
                string row = SmileyRows[y];
                for (int x = 0; x < 11; x++)
                {
                    char ch = row[x];
                    if (ch == ' ') continue;
                    Color col = (ch == 'X') ? outline : face;
                    sb.Draw(pixel, new Rectangle(ox + x * cell, oy + y * cell, cell, cell), col);
                }
            }
        }

        /// <summary>
        /// Draws a crisp 16-bit Stardew pixel-art tile target cursor (4 notched L-corner brackets + faint fill)
        /// for Tap-to-Move destinations and Safe 2-Tap selections. Subtle and non-distracting.
        /// </summary>
        public static void DrawPixelTileTarget(SpriteBatch sb, Texture2D pixel, Rectangle r, Color accent, float fillAlpha = 0.14f)
        {
            if (sb == null || pixel == null || r.Width < 12 || r.Height < 12)
                return;

            int px = Math.Clamp(Math.Min(r.Width, r.Height) / 14, 2, 5);
            int arm = Math.Clamp(Math.Min(r.Width, r.Height) / 4, px * 2, Math.Min(r.Width, r.Height) / 3);
            Color shade = new Color(20, 14, 8) * 0.65f;

            // Very soft inner tint so terrain remains crystal clear
            sb.Draw(pixel, new Rectangle(r.X + px, r.Y + px, r.Width - px * 2, r.Height - px * 2), accent * fillAlpha);

            // Helper lambda pattern via local helper
            void DrawCorner(int cx, int cy, int dx, int dy)
            {
                // Dark pixel outer shadow (offset 1 step)
                int hx = dx > 0 ? cx : cx - arm;
                int vy = dy > 0 ? cy : cy - arm;
                sb.Draw(pixel, new Rectangle(hx, cy + (dy > 0 ? -px : px), arm, px), shade);
                sb.Draw(pixel, new Rectangle(cx + (dx > 0 ? -px : px), vy, px, arm), shade);

                // Bright pixel L-bracket
                sb.Draw(pixel, new Rectangle(hx, cy, arm, px), accent * 0.92f);
                sb.Draw(pixel, new Rectangle(cx, vy, px, arm), accent * 0.92f);
            }

            DrawCorner(r.X, r.Y, 1, 1);
            DrawCorner(r.Right - px, r.Y, -1, 1);
            DrawCorner(r.X, r.Bottom - px, 1, -1);
            DrawCorner(r.Right - px, r.Bottom - px, -1, -1);
        }

        /// <summary>
        /// Draws a crisp 16-bit pixel aiming reticle for Slingshot drag-to-aim.
        /// </summary>
        public static void DrawPixelCrosshair(SpriteBatch sb, Texture2D pixel, Vector2 center, float radius, int vpH)
        {
            if (sb == null || pixel == null) return;
            EnsurePixelCircleTextures(sb.GraphicsDevice);

            int px = Step(vpH);
            int d = Math.Max(16, (int)(radius * 2f));
            var ringR = new Rectangle((int)(center.X - radius), (int)(center.Y - radius), d, d);
            var outR = new Rectangle(ringR.X - px, ringR.Y - px, ringR.Width + px * 2, ringR.Height + px * 2);

            Color aimRed = new Color(236, 92, 68) * 0.86f;
            Color dark = new Color(28, 14, 10) * 0.72f;
            if (_pxCircleRing != null)
            {
                sb.Draw(_pxCircleRing, outR, dark);
                sb.Draw(_pxCircleRing, ringR, aimRed);
            }

            int cx = (int)center.X;
            int cy = (int)center.Y;
            int tick = Math.Max(px * 2, (int)(radius * 0.36f));
            int gap = Math.Max(px * 2, (int)(radius * 0.35f));
            // 4 pixel crosshair arms + center pip
            sb.Draw(pixel, new Rectangle(cx - px / 2, cy - gap - tick, px, tick), aimRed);
            sb.Draw(pixel, new Rectangle(cx - px / 2, cy + gap, px, tick), aimRed);
            sb.Draw(pixel, new Rectangle(cx - gap - tick, cy - px / 2, tick, px), aimRed);
            sb.Draw(pixel, new Rectangle(cx + gap, cy - px / 2, tick, px), aimRed);
            sb.Draw(pixel, new Rectangle(cx - px, cy - px, px * 2, px * 2), new Color(255, 240, 180) * 0.94f);
        }

        private static void GetRolePalette(PixelRole role, bool pressed, out Color fill, out Color outer, out Color hi, out Color lo, out Color ink)
        {
            outer = new Color(24, 14, 8) * (pressed ? 0.88f : 0.64f);
            ink = new Color(250, 238, 208) * (pressed ? 0.98f : 0.86f);

            if (pressed || role == PixelRole.Active)
            {
                fill = new Color(184, 124, 42) * 0.76f;
                hi = new Color(255, 228, 148) * 0.82f;
                lo = new Color(96, 54, 18) * 0.78f;
                ink = new Color(255, 248, 224);
                if (role == PixelRole.Special && pressed)
                {
                    fill = new Color(186, 62, 48) * 0.84f;
                    hi = new Color(248, 148, 130) * 0.80f;
                }
                else if (role == PixelRole.Action && pressed)
                {
                    fill = new Color(76, 152, 82) * 0.80f;
                    hi = new Color(170, 235, 166) * 0.78f;
                }
                return;
            }

            switch (role)
            {
                case PixelRole.Tool:
                    fill = new Color(128, 86, 36) * 0.48f;
                    hi = new Color(244, 206, 134) * 0.34f;
                    lo = new Color(46, 26, 10) * 0.42f;
                    break;
                case PixelRole.Action:
                    fill = new Color(56, 108, 62) * 0.46f;
                    hi = new Color(172, 224, 164) * 0.32f;
                    lo = new Color(22, 48, 24) * 0.42f;
                    break;
                case PixelRole.Special:
                    fill = new Color(136, 52, 42) * 0.56f;
                    hi = new Color(238, 158, 142) * 0.36f;
                    lo = new Color(62, 20, 16) * 0.48f;
                    break;
                case PixelRole.CustomKey:
                    fill = new Color(48, 38, 28) * 0.44f;
                    hi = new Color(222, 196, 152) * 0.26f;
                    lo = new Color(18, 12, 8) * 0.36f;
                    break;
                case PixelRole.Warn:
                    fill = new Color(188, 64, 34) * 0.88f;
                    hi = new Color(255, 222, 124) * 0.85f;
                    lo = new Color(98, 24, 14) * 0.80f;
                    ink = Color.White;
                    break;
                default: // Neutral subtle Stardew dark wood
                    fill = new Color(42, 29, 19) * 0.44f;
                    hi = new Color(228, 198, 150) * 0.24f;
                    lo = new Color(16, 10, 6) * 0.34f;
                    break;
            }
        }
    }
}
