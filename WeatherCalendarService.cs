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
        private static volatile string _lastCity = "";
        private static volatile string _lastLang = "";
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
            string lang = Lang.Code;
            if (!force && _weather != null &&
                string.Equals(_lastCity, norm, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_lastLang, lang, StringComparison.OrdinalIgnoreCase) &&
                (DateTime.Now - _weather.FetchedAt).TotalMinutes < 30)
                return;

            if (Interlocked.CompareExchange(ref _fetching, 1, 0) != 0) return;
            Task.Run(async () =>
            {
                try
                {
                    string q = string.IsNullOrEmpty(norm) ? "" : Uri.EscapeDataString(norm);
                    string url = $"https://wttr.in/{q}?format=j1&lang={lang}";
                    string json = await Http.GetStringAsync(url).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    var curArr = root.GetProperty("current_condition");
                    var cur = curArr[0];
                    string tempC = cur.GetProperty("temp_C").GetString();
                    string feelsC = cur.GetProperty("FeelsLikeC").GetString();
                    string wind = cur.TryGetProperty("windspeedKmph", out var w) ? w.GetString() : "";
                    string code = cur.TryGetProperty("weatherCode", out var wc) ? wc.GetString() : "";
                    string langProp = $"lang_{lang}";
                    string desc = "";
                    if (cur.TryGetProperty(langProp, out var lcur) && lcur.GetArrayLength() > 0)
                        desc = lcur[0].GetProperty("value").GetString();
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
                                if (h4.TryGetProperty(langProp, out var hl) && hl.GetArrayLength() > 0)
                                    dDesc = hl[0].GetProperty("value").GetString();
                                else if (h4.TryGetProperty("weatherDesc", out var hwd) && hwd.GetArrayLength() > 0)
                                    dDesc = hwd[0].GetProperty("value").GetString();
                            }
                            days.Add(new WeatherDay { Date = dStr, TempMin = tMin, TempMax = tMax, Desc = dDesc });
                        }
                    }

                    _weather = new WeatherInfo
                    {
                        City = string.IsNullOrEmpty(areaName) ? Lang.Get("Weather_LocationFallback") : areaName,
                        Temp = $"{tempC}°",
                        FeelsLike = $"{feelsC}°",
                        Desc = desc ?? "",
                        Icon = WeatherGlyph(code),
                        Wind = string.IsNullOrEmpty(wind) ? "" : Lang.Format("Weather_WindUnit", wind),
                        Forecast = days,
                        FetchedAt = DateTime.Now
                    };
                    _lastCity = norm;
                    _lastLang = lang;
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
        private static List<CalendarEvent> _cachedEvents;
        private static long _cachedEventsTicks = -1;
        public static event Action EventsUpdated;

        public static List<CalendarEvent> LoadEvents()
        {
            try
            {
                if (!File.Exists(EventsFile))
                {
                    _cachedEvents = new List<CalendarEvent>();
                    _cachedEventsTicks = 0;
                    return new List<CalendarEvent>();
                }
                long ticks = File.GetLastWriteTimeUtc(EventsFile).Ticks;
                if (_cachedEvents != null && ticks == _cachedEventsTicks)
                    return _cachedEvents.Select(e => new CalendarEvent { Id = e.Id, Date = e.Date, Time = e.Time, Title = e.Title }).ToList();

                var parsed = JsonSerializer.Deserialize<List<CalendarEvent>>(File.ReadAllText(EventsFile), JsonOpts) ?? new List<CalendarEvent>();
                _cachedEvents = parsed;
                _cachedEventsTicks = ticks;
                return parsed.Select(e => new CalendarEvent { Id = e.Id, Date = e.Date, Time = e.Time, Title = e.Title }).ToList();
            }
            catch { return new List<CalendarEvent>(); }
        }

        public static void SaveEvents(List<CalendarEvent> events)
        {
            try
            {
                Directory.CreateDirectory(Theme.Folder);
                var list = events ?? new List<CalendarEvent>();
                File.WriteAllText(EventsFile, JsonSerializer.Serialize(list, JsonOpts));
                _cachedEvents = list.Select(e => new CalendarEvent { Id = e.Id, Date = e.Date, Time = e.Time, Title = e.Title }).ToList();
                _cachedEventsTicks = File.GetLastWriteTimeUtc(EventsFile).Ticks;
                EventsUpdated?.Invoke();
            }
            catch { }
        }

        /// <summary>Возвращает ближайшее предстоящее (или идущее последние 15 минут) событие для виджета на панели.</summary>
        public static (bool hasEvent, string dayTag, string title, string timeLabel, string tooltip) GetNextEventSummary()
        {
            var now = DateTime.Now;
            var list = LoadEvents();
            CalendarEvent bestEv = null;
            DateTime bestAt = DateTime.MaxValue;

            foreach (var ev in list)
            {
                if (ev == null || string.IsNullOrWhiteSpace(ev.Date) || string.IsNullOrWhiteSpace(ev.Title)) continue;
                if (!DateTime.TryParseExact(ev.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var d))
                    continue;

                TimeSpan tod = new TimeSpan(9, 0, 0);
                if (!string.IsNullOrWhiteSpace(ev.Time) && TimeSpan.TryParseExact(ev.Time.Trim(), @"h\:mm",
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedT))
                    tod = parsedT;
                else if (!string.IsNullOrWhiteSpace(ev.Time) && TimeSpan.TryParse(ev.Time.Trim(), out var parsedAny))
                    tod = parsedAny;

                DateTime at = d.Date + tod;
                if (at < now.AddMinutes(-15) || at > now.AddDays(14)) continue;
                if (at < bestAt)
                {
                    bestAt = at;
                    bestEv = ev;
                }
            }

            if (bestEv == null)
            {
                string todayTag = $"{ShortDayName(now.DayOfWeek)} {now.Day}";
                return (false, todayTag, Lang.Get("Event_None"), Lang.Get("Event_ClickAdd"), Lang.Get("Cal_NewEventHint"));
            }

            string dayTag = $"{ShortDayName(bestAt.DayOfWeek)} {bestAt.Day}";
            string timeText = string.IsNullOrWhiteSpace(bestEv.Time) ? bestAt.ToString("HH:mm") : bestEv.Time.Trim();
            TimeSpan left = bestAt - now;
            string countdown;
            if (left.TotalMinutes <= 0)
                countdown = $"{Lang.Get("Event_Now")} · {timeText}";
            else if (left.TotalMinutes < 60)
                countdown = $"{timeText} · " + Lang.Format("Event_InMins", Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)));
            else if (bestAt.Date == now.Date)
                countdown = $"{timeText} · " + Lang.Format("Event_InHoursMins", (int)left.TotalHours, left.Minutes);
            else if (bestAt.Date == now.Date.AddDays(1))
                countdown = $"{Lang.Get("Event_Tomorrow")} {timeText}";
            else
                countdown = $"{bestAt:dd.MM} {timeText}";

            string tip = $"{bestEv.Title}\n{bestAt.ToString("dddd, d MMMM", Lang.Culture)} {timeText}";
            return (true, dayTag, bestEv.Title.Trim(), countdown, tip);
        }

        private static string ShortDayName(DayOfWeek dw)
        {
            string s = Lang.Culture.DateTimeFormat.AbbreviatedDayNames[(int)dw];
            return string.IsNullOrEmpty(s) ? dw.ToString()[..2].ToUpperInvariant() : s.TrimEnd('.').ToUpper(Lang.Culture);
        }
    }
}
