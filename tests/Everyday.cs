using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Shijian;

internal static partial class Verify
{
    static partial void OtherChecks()
    {
        CalendarChecks();
        MealChecks();
        ScreenshotChecks();
        Extended();
    }

    static partial void Extended();

    static void CalendarChecks()
    {
        var cities = Meetings.Cities();
        var ny = cities.First(c => c.Name == "纽约");
        var gap = new DateTime(2026, 3, 8, 2, 30, 0);
        Reject(() => Meetings.Utc(gap, ny.Zone, false), "daylight-saving gap rejected");
        var fold = new DateTime(2026, 11, 1, 1, 30, 0);
        Is(
            Meetings.Utc(fold, ny.Zone, true) - Meetings.Utc(fold, ny.Zone, false) == TimeSpan.FromHours(1),
            "ambiguous local time disambiguation"
        );
        var beijing = cities.First(c => c.Name == "北京");
        var tokyo = cities.First(c => c.Name == "东京");
        var after = new DateTime(2026, 12, 1, 23, 57, 0, DateTimeKind.Utc);
        var slots = Meetings.Slots(after, beijing.Zone, new[] { tokyo }, 30, 9, 18, true);
        Is(
            slots[0] == new DateTime(2026, 12, 2, 1, 0, 0, DateTimeKind.Utc)
                && slots.All(d => d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday),
            "shared work hours in local zones"
        );
        var ics = Meetings.Calendar(slots[0], 30, "见面,聊聊");
        Is(
            ics.Contains("DTSTART:20261202T010000Z")
                && ics.Contains("DTEND:20261202T013000Z")
                && ics.Contains(@"见面\,聊聊"),
            "meeting calendar UTC export"
        );
        Is(
            Clips.Join(new[] { "a\nb", "c" }, 3)
                == "> a" + Environment.NewLine + "> b" + Environment.NewLine + Environment.NewLine + "> c",
            "multi-line clipping quote"
        );
        Is(
            LaunchTargets.Parse("https://example.com\nhttps://example.com/").Count == 1,
            "normalized scene targets"
        );
        Reject(() => LaunchTargets.Normalize("some command -arg"), "launcher requires explicit target");
    }

    static void MealChecks()
    {
        var first = Meals.Recipe(
            "a",
            "汤",
            2,
            new List<Ingredient>
            {
                new Ingredient
                {
                    Name = "番茄",
                    Amount = .5m,
                    Unit = "kg",
                },
                new Ingredient { Name = "盐", Unit = "" },
            }
        );
        var second = Meals.Recipe(
            "b",
            "菜",
            1,
            new List<Ingredient>
            {
                new Ingredient
                {
                    Name = "番茄",
                    Amount = 150,
                    Unit = "克",
                },
            }
        );
        var monday = new DateTime(2026, 11, 30);
        var doc = new XElement(
            "meals",
            Meals.Plan(first, monday, "午餐", 1),
            Meals.Plan(second, monday.AddDays(2), "晚餐", 2),
            Meals.Plan(first, monday.AddDays(7), "晚餐", 1)
        );
        var list = Meals.List(Meals.Week(doc, new DateTime(2026, 12, 2)));
        Is(
            list.Single(x => x.Name == "番茄").Display == "550克"
                && list.Single(x => x.Name == "盐").Display == "适量",
            "weekly shopping scales recipes and normalizes mass"
        );
        first.SetAttributeValue("name", "edited");
        Is(
            (string)doc.Elements("meal").First().Element("recipe").Attribute("name") == "汤",
            "planned dish retains recipe snapshot"
        );
    }

    static void ScreenshotChecks()
    {
        var langs = Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages;
        if (langs.Count == 0)
            return;
        var folder = Path.Combine(root, "截图集");
        Directory.CreateDirectory(folder);
        var im = Path.Combine(folder, "例子.png");
        using (var bmp = new Bitmap(1100, 220))
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Microsoft YaHei UI", 56))
        {
            g.Clear(Color.White);
            g.DrawString("咖啡订单", font, Brushes.Black, 20, 20);
            bmp.Save(im, ImageFormat.Png);
        }
        var file = Path.Combine(root, "index.sjocr");
        var first = ScreenshotIndex
            .Build(folder, langs[0].LanguageTag, file, null, false, T, Progress)
            .GetAwaiter()
            .GetResult();
        var loaded = ScreenshotIndex.Load(file);
        Is(
            first.New == 1 && ScreenshotIndex.Find(loaded, "订单").Count() == 1,
            "screenshot index searchable OCR"
        );
        var cached = ScreenshotIndex
            .Build(folder, langs[0].LanguageTag, file, loaded, false, T, Progress)
            .GetAwaiter()
            .GetResult();
        Is(cached.Reused == 1 && cached.New == 0, "incremental screenshot index");
        var cancelled = ScreenshotIndex
            .Build(folder, langs[0].LanguageTag, file, loaded, true, new CancellationToken(true), Progress)
            .GetAwaiter()
            .GetResult();
        Is(
            cancelled.Partial && cancelled.Index.Elements("image").Count() == 1,
            "cancelled reindex preserves cached results"
        );
    }
}
