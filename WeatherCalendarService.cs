using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTaskbar
{
    internal sealed class WeatherDay
    {
        public string Date { get; init; }
        public string TempMin { get; init; }
        public string TempMax { get; init; }
        public string Desc { get; init; }
    }

    internal sealed class WeatherInfo
    {
        public string City { get; init; }
        public string Temp { get; init; }
        public string FeelsLike { get; init; }
        public string Desc { get; init; }
        public string Icon { get; init; }
        public string Wind { get; init; }
        public List<WeatherDay> Forecast { get; init; } = new();
        public DateTime FetchedAt { get; init; }
    }

    internal sealed class CalendarEvent
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Date { get; set; } // yyyy-MM-dd
        public string Time { get; set; } // HH:mm
        public string Title { get; set; }
    }

    /// <summary>
    /// Погода (wttr.in / Open-Meteo fallback без API-ключей) и локальные напоминания календаря.
    /// </summary>
    internal static class WeatherCalendarService
    {
        private static readonly HttpClient Http = CreateClient();
        private static volatile WeatherInfo _weather;
        private static string _lastCity = "";
        private static int _fetching;

        public static WeatherInfo CurrentWeather => _weather;

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("CustomTaskbar/1.0");
            return c;
        }

        public static void RefreshWeatherAsync(string city, bool force = false)
        {
            string norm = (city ?? "").Trim();
            if (!force && _weather != null &&
                string.Equals(_lastCity, norm, StringComparison.OrdinalIgnoreCase) &&
                (DateTime.Now - _weather.FetchedAt).TotalMinutes < 30)
                return;

            if (Interlocked.CompareExchange(ref _fetching, 1, 0) != 0) return;
            _lastCity = norm;
            Task.Run(async () =>
            {
                try
                {
                    string q = string.IsNullOrEmpty(norm) ? "" : Uri.EscapeDataString(norm);
                    string url = $"https://wttr.in/{q}?format=j1&lang=ru";
                    string json = await Http.GetStringAsync(url).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    var curArr = root.GetProperty("current_condition");
                    var cur = curArr[0];
                    string tempC = cur.GetProperty("temp_C").GetString();
                    string feelsC = cur.GetProperty("FeelsLikeC").GetString();
                    string wind = cur.TryGetProperty("windspeedKmph", out var w) ? w.GetString() : "";
                    string code = cur.TryGetProperty("weatherCode", out var wc) ? wc.GetString() : "";
                    string desc = "";
                    if (cur.TryGetProperty("lang_ru", out var lru) && lru.GetArrayLength() > 0)
                        desc = lru[0].GetProperty("value").GetString();
                    else if (cur.TryGetProperty("weatherDesc", out var wd) && wd.GetArrayLength() > 0)
                        desc = wd[0].GetProperty("value").GetString();

                    string areaName = norm;
                    if (string.IsNullOrEmpty(areaName) && root.TryGetProperty("nearest_area", out var na) && na.GetArrayLength() > 0)
                    {
                        var a0 = na[0];
                        if (a0.TryGetProperty("areaName", out var an) && an.GetArrayLength() > 0)
                            areaName = an[0].GetProperty("value").GetString();
                    }

                    var days = new List<WeatherDay>();
                    if (root.TryGetProperty("weather", out var wList))
                    {
                        foreach (var d in wList.EnumerateArray().Take(3))
                        {
                            string dStr = d.TryGetProperty("date", out var dEl) ? dEl.GetString() : "";
                            string tMin = d.TryGetProperty("mintempC", out var mn) ? mn.GetString() : "";
                            string tMax = d.TryGetProperty("maxtempC", out var mx) ? mx.GetString() : "";
                            string dDesc = "";
                            if (d.TryGetProperty("hourly", out var hArr) && hArr.GetArrayLength() > 4)
                            {
                                var h4 = hArr[4];
                                if (h4.TryGetProperty("lang_ru", out var hl) && hl.GetArrayLength() > 0)
                                    dDesc = hl[0].GetProperty("value").GetString();
                            }
                            days.Add(new WeatherDay { Date = dStr, TempMin = tMin, TempMax = tMax, Desc = dDesc });
                        }
                    }

                    _weather = new WeatherInfo
                    {
                        City = string.IsNullOrEmpty(areaName) ? "Локация" : areaName,
                        Temp = $"{tempC}°",
                        FeelsLike = $"{feelsC}°",
                        Desc = desc ?? "",
                        Icon = WeatherGlyph(code),
                        Wind = string.IsNullOrEmpty(wind) ? "" : $"{wind} км/ч",
                        Forecast = days,
                        FetchedAt = DateTime.Now
                    };
                }
                catch { }
                finally { Interlocked.Exchange(ref _fetching, 0); }
            });
        }

        private static string WeatherGlyph(string code)
        {
            if (!int.TryParse(code, out int c)) return "☀";
            return c switch
            {
                113 => "☀",
                116 => "⛅",
                119 or 122 => "☁",
                143 or 248 or 260 => "🌫",
                >= 200 and <= 202 or >= 386 and <= 395 => "⛈",
                >= 179 and <= 230 or >= 320 and <= 371 => "❄",
                _ => "🌧"
            };
        }

        private static string EventsFile => Path.Combine(Theme.Folder, "events.json");
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        public static List<CalendarEvent> LoadEvents()
        {
            try
            {
                if (!File.Exists(EventsFile)) return new List<CalendarEvent>();
                return JsonSerializer.Deserialize<List<CalendarEvent>>(File.ReadAllText(EventsFile), JsonOpts) ?? new List<CalendarEvent>();
            }
            catch { return new List<CalendarEvent>(); }
        }

        public static void SaveEvents(List<CalendarEvent> events)
        {
            try
            {
                Directory.CreateDirectory(Theme.Folder);
                File.WriteAllText(EventsFile, JsonSerializer.Serialize(events ?? new List<CalendarEvent>(), JsonOpts));
            }
            catch { }
        }
    }
}
