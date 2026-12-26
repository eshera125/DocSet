using System.Globalization;

using DocSet.Application.Acts;

namespace DocSet.Application.Poc;

/// <summary>
/// Генератор тестовых строк в памяти. Детерминирован (фиксированное зерно), чтобы замеры повторялись.
/// Данные вымышленные и не связаны с реальными объектами. Небольшая доля строк намеренно содержит
/// ошибки (пустое наименование, окончание раньше начала), чтобы была видна подсветка проверки.
/// </summary>
public static class TestDataGenerator
{
    private static readonly (string Name, string Unit)[] Works =
    [
        ("Устройство бетонной подготовки", "м3"),
        ("Армирование фундаментной плиты", "т"),
        ("Бетонирование фундаментной плиты", "м3"),
        ("Гидроизоляция фундамента", "м2"),
        ("Обратная засыпка пазух котлована", "м3"),
        ("Армирование колонн", "т"),
        ("Бетонирование колонн", "м3"),
        ("Армирование перекрытия", "т"),
        ("Бетонирование перекрытия", "м3"),
        ("Кладка наружных стен из газобетона", "м3"),
        ("Кладка перегородок из кирпича", "м3"),
        ("Монтаж металлоконструкций каркаса", "т"),
        ("Устройство пароизоляции кровли", "м2"),
        ("Утепление кровли минераловатными плитами", "м2"),
        ("Устройство кровли из ПВХ-мембраны", "м2"),
        ("Монтаж трубопроводов отопления", "м"),
        ("Монтаж трубопроводов водоснабжения", "м"),
        ("Прокладка кабельных линий", "м"),
        ("Монтаж вентиляционных воздуховодов", "м2"),
        ("Устройство цементно-песчаной стяжки", "м2"),
        ("Монтаж оконных блоков", "шт"),
        ("Монтаж дверных блоков", "шт"),
        ("Штукатурка стен", "м2"),
        ("Огнезащита металлоконструкций", "м2"),
        ("Антикоррозионная защита закладных деталей", "шт"),
    ];

    private static readonly string[] Sections = ["Секция 1", "Секция 2", "Секция 3", "Секция 4", "Паркинг", "ИТП", "Кровля"];
    private static readonly string[] Letters = ["А", "Б", "В", "Г", "Д", "Е", "Ж", "И", "К"];
    private static readonly string[] Notes = ["", "", "", "", "", "Скрытые работы", "По замечанию технадзора", "Повторное освидетельствование", "Исполнительная схема приложена"];

    public static List<ActRow> Generate(int count, int seed = 20260101)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var random = new Random(seed);
        var baseDate = new DateTime(2026, 1, 12);
        var rows = new List<ActRow>(count);
        for (int i = 0; i < count; i++)
        {
            var (work, unit) = Works[random.Next(Works.Length)];
            int axisFrom = random.Next(1, 12);
            int letterFrom = random.Next(Letters.Length - 2);
            var start = baseDate.AddDays(random.Next(0, 300));
            var end = start.AddDays(random.Next(0, 21));
            int floor = random.Next(-2, 18);
            decimal volume = unit switch
            {
                "шт" => random.Next(1, 60),
                "т" => Math.Round((decimal)(random.NextDouble() * 40), 3),
                _ => Math.Round((decimal)(random.NextDouble() * 900), 2),
            };

            var row = new ActRow
            {
                ActKind = PickKind(random),
                WorkName = work,
                Location = $"{Sections[random.Next(Sections.Length)]}, оси {axisFrom}-{axisFrom + random.Next(1, 6)}/{Letters[letterFrom]}-{Letters[letterFrom + 1 + random.Next(1)]}",
                Level = floor < 0 ? $"отм. {floor * 3.3m:0.000}" : $"{floor + 1} этаж",
                Unit = unit,
                Status = PickStatus(random),
                Note = Notes[random.Next(Notes.Length)],
            };
            row.NumberText = (i + 1).ToString(CultureInfo.InvariantCulture);
            row.VolumeText = volume.ToString(CultureInfo.InvariantCulture);
            row.StartDateText = start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            row.EndDateText = end.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            row.ActDateText = end.AddDays(1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

            // Намеренные ошибки для демонстрации проверки.
            if (i % 197 == 96)
            {
                row.WorkName = string.Empty;
            }

            if (i % 211 == 105)
            {
                row.EndDateText = start.AddDays(-3).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            }

            if (i % 7 == 0)
            {
                row.IsSelected = true;
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string PickKind(Random random)
    {
        int x = random.Next(100);
        return x switch
        {
            < 70 => "АОСР",
            < 80 => "АООК",
            < 88 => "АОУСИТО",
            < 96 => "АОГРОКС",
            _ => "АРООКС",
        };
    }

    private static string PickStatus(Random random)
    {
        int x = random.Next(100);
        return x switch
        {
            < 45 => "Черновик",
            < 75 => "Готов",
            < 95 => "Подписан",
            _ => "Отменён",
        };
    }
}
