using System.Globalization;

namespace KeePassXCCardPrint.Services;

// Version limits refer to a 50 mm symbol including four quiet modules per edge.
// These are proposed physical profiles, not camera certifications.
internal readonly record struct QrDensityProfile(int Number,int MaxVersion,int PacketBytes)
{
    internal double ModuleMm => 50d / (4 * MaxVersion + 25);
    internal string Label(string language) => Number switch
    {
        1 => TemplateEditorLayout.L(language,"Очень низкая","Дуже низька","Very low"),
        2 => TemplateEditorLayout.L(language,"Низкая","Низька","Low"),
        3 => TemplateEditorLayout.L(language,"Средняя","Середня","Medium"),
        4 => TemplateEditorLayout.L(language,"Высокая","Висока","High"),
        _ => TemplateEditorLayout.L(language,"Очень высокая","Дуже висока","Very high")
    };
    internal string Guidance(string language) => Number switch
    {
        1 => TemplateEditorLayout.L(language,"Крупнейшие модули; больше карточек.","Найбільші модулі; більше карток.","Largest modules; more cards."),
        2 => TemplateEditorLayout.L(language,"Повышенный запас читаемости.","Підвищений запас читабельності.","Extra readability margin."),
        3 => TemplateEditorLayout.L(language,"Предварительный баланс размера и читаемости.","Попередній баланс розміру та читабельності.","Provisional size/readability balance."),
        4 => TemplateEditorLayout.L(language,"Меньше карточек; проверьте принтер и камеру.","Менше карток; перевірте принтер і камеру.","Fewer cards; test printer and camera."),
        _ => TemplateEditorLayout.L(language,"Наименьшие модули; только после физических испытаний.","Найменші модулі; лише після фізичних випробувань.","Smallest modules; qualify the physical setup first.")
    };
    internal string Description(string language) => Label(language) + " · ≥ " + ModuleMm.ToString("0.000",CultureInfo.InvariantCulture)+" mm · V"+MaxVersion;
}
internal static class QrDensityProfiles
{
    internal static int Normalize(int number,int fallback=3) => number is >=1 and <=5?number:fallback;
    internal static QrDensityProfile Get(int number) => Normalize(number) switch
    {
        1=>new(1,15,292), 2=>new(2,18,394), 3=>new(3,20,482),
        4=>new(4,24,624), _=>new(5,25,704)
    };
    internal static double ApplicationMinimum(double mapped,int number)
    {
        double minimum=double.IsFinite(mapped)?Math.Clamp(mapped,.35,.5):.4;
        // Zero retains the exact pre-12.6 mapping/template behavior. With an
        // explicit global profile, a stricter per-field floor still wins.
        return number is >=1 and <=5?Math.Max(minimum,Get(number).ModuleMm):minimum;
    }
}
