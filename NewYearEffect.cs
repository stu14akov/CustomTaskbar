using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CustomTaskbar
{
    /// <summary>
    /// Лёгкий новогодний оверлей (падающий снег + светящаяся гирлянда сверху) поверх панели задач или меню Пуск.
    /// Полностью отключается и не тратит CPU, когда ивент не активен или окно скрыто.
    /// </summary>
    internal sealed class NewYearEffect
    {
        private readonly Canvas _canvas;
        private readonly bool _compact;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
        private readonly Random _rng = new();

        private class Flake
        {
            public Ellipse Shape;
            public TranslateTransform Transform;
            public double X, Y, SpeedY, DriftAmp, Phase, Size;
        }

        private class Bulb
        {
            public Ellipse Glow, Core;
            public Color BaseColor;
            public double Phase;
        }

        private readonly List<Flake> _flakes = new();
        private readonly List<Bulb> _bulbs = new();
        private Path _wire;
        private double _builtW, _builtH, _tick;
        private bool _enabled;

        private static readonly Color[] Palette =
        {
            Color.FromRgb(0xFF, 0xD2, 0x57), // тёплый золотой
            Color.FromRgb(0xFF, 0x5E, 0x6C), // рубиновый
            Color.FromRgb(0x4E, 0xE6, 0xA8), // изумрудный
            Color.FromRgb(0x6C, 0xDC, 0xFF), // морозный голубой
            Color.FromRgb(0xC5, 0x8F, 0xFF), // сиреневый огонёк
        };

        public NewYearEffect(Canvas canvas, bool compact = true)
        {
            _canvas = canvas;
            _compact = compact;
            _timer.Tick += (_, _) => Step();
            _canvas.SizeChanged += (_, _) => { if (_enabled) EnsureBuilt(); };
        }

        public void SetActive(bool active)
        {
            if (_enabled == active)
            {
                if (_enabled && !_timer.IsEnabled) _timer.Start();
                return;
            }
            _enabled = active;
            if (!active)
            {
                _timer.Stop();
                _flakes.Clear();
                _bulbs.Clear();
                _wire = null;
                _builtW = 0; _builtH = 0;
                _canvas.Children.Clear();
                _canvas.Visibility = Visibility.Collapsed;
            }
            else
            {
                _canvas.Visibility = Visibility.Visible;
                EnsureBuilt();
                _timer.Start();
            }
        }

        public void Pause() => _timer.Stop();

        public void Resume()
        {
            if (_enabled && !_timer.IsEnabled)
            {
                EnsureBuilt();
                _timer.Start();
            }
        }

        private void EnsureBuilt()
        {
            double w = _canvas.ActualWidth;
            double h = _canvas.ActualHeight;
            if (w < 20 || h < 10) return;
            if (Math.Abs(w - _builtW) < 4 && Math.Abs(h - _builtH) < 4) return;
            _builtW = w; _builtH = h;

            _canvas.Children.Clear();
            _flakes.Clear();
            _bulbs.Clear();

            // 1. Нить гирлянды вдоль верхнего края (лёгкие дуги).
            double sag = _compact ? 5.0 : 9.0;
            double span = _compact ? 42.0 : 62.0;
            var wireGeom = new PathGeometry();
            var fig = new PathFigure { StartPoint = new Point(0, 1.5) };
            for (double x = 0; x < w; x += span)
            {
                double x2 = Math.Min(w, x + span);
                double mid = (x + x2) / 2.0;
                fig.Segments.Add(new QuadraticBezierSegment(new Point(mid, 1.5 + sag), new Point(x2, 1.5), true));
            }
            wireGeom.Figures.Add(fig);
            _wire = new Path
            {
                Data = wireGeom,
                Stroke = new SolidColorBrush(Color.FromArgb(0x55, 0xD8, 0xEC, 0xFF)),
                StrokeThickness = 1
            };
            _canvas.Children.Add(_wire);

            // Лампочки гирлянды
            double bulbStep = _compact ? 26.0 : 34.0;
            int idx = 0;
            for (double x = 14; x < w - 10; x += bulbStep)
            {
                // Положение по дуге: параболическое провисание внутри сегмента span
                double u = (x % span) / span;
                double y = 1.5 + 4.0 * sag * u * (1.0 - u);
                var color = Palette[idx % Palette.Length];

                double glowSize = _compact ? 11 : 14;
                double coreSize = _compact ? 4.2 : 5.2;

                var glow = new Ellipse
                {
                    Width = glowSize, Height = glowSize,
                    Fill = new RadialGradientBrush(
                        Color.FromArgb(0xAA, color.R, color.G, color.B),
                        Color.FromArgb(0x00, color.R, color.G, color.B)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(glow, x - glowSize / 2);
                Canvas.SetTop(glow, y - glowSize / 2);
                _canvas.Children.Add(glow);

                var core = new Ellipse
                {
                    Width = coreSize, Height = coreSize,
                    Fill = new SolidColorBrush(color),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(core, x - coreSize / 2);
                Canvas.SetTop(core, y - coreSize / 2);
                _canvas.Children.Add(core);

                _bulbs.Add(new Bulb { Glow = glow, Core = core, BaseColor = color, Phase = idx * 0.7 });
                idx++;
            }

            // 2. Падающие снежинки
            int count = Math.Clamp((int)(w / (_compact ? 42 : 34)), 10, _compact ? 36 : 42);
            for (int i = 0; i < count; i++)
            {
                double size = (_compact ? 1.8 : 2.2) + _rng.NextDouble() * (_compact ? 2.4 : 3.4);
                byte alpha = (byte)_rng.Next(110, 225);
                double x0 = _rng.NextDouble() * w;
                double y0 = _rng.NextDouble() * h;
                var tr = new TranslateTransform(x0, y0);
                var el = new Ellipse
                {
                    Width = size, Height = size,
                    Fill = new SolidColorBrush(Color.FromArgb(alpha, 0xF0, 0xF8, 0xFF)),
                    IsHitTestVisible = false,
                    RenderTransform = tr
                };
                var fl = new Flake
                {
                    Shape = el,
                    Transform = tr,
                    X = x0,
                    Y = y0,
                    SpeedY = (_compact ? 0.35 : 0.7) + _rng.NextDouble() * (_compact ? 0.55 : 0.9),
                    DriftAmp = 0.25 + _rng.NextDouble() * 0.5,
                    Phase = _rng.NextDouble() * Math.PI * 2,
                    Size = size
                };
                _canvas.Children.Add(el);
                _flakes.Add(fl);
            }
        }

        private void Step()
        {
            if (!_enabled || !_canvas.IsVisible) return;
            EnsureBuilt();
            if (_builtW <= 0 || _builtH <= 0) return;

            _tick += 0.08;

            // Мерцание гирлянды
            for (int i = 0; i < _bulbs.Count; i++)
            {
                var b = _bulbs[i];
                double wave = 0.55 + 0.45 * Math.Sin(_tick * 1.4 + b.Phase);
                b.Glow.Opacity = wave;
                b.Core.Opacity = 0.65 + 0.35 * wave;
            }

            // Снежинки
            for (int i = 0; i < _flakes.Count; i++)
            {
                var f = _flakes[i];
                f.Y += f.SpeedY;
                f.X += Math.Sin(_tick * 0.6 + f.Phase) * f.DriftAmp;
                if (f.Y > _builtH + 4)
                {
                    f.Y = -f.Size - 2;
                    f.X = _rng.NextDouble() * _builtW;
                }
                if (f.X < -6) f.X = _builtW + 4;
                else if (f.X > _builtW + 6) f.X = -4;
                f.Transform.X = f.X;
                f.Transform.Y = f.Y;
            }
        }
    }
}
