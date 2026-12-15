using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.ViewModels;

public sealed partial class ShellViewModel
{
    private string ArchiveTemplateSectionHelp(string section) => section switch
    {
        "archive-content" => LArchive("Это состав двоичного QR, а не открытых подписей. Шаблон задаёт начальные значения; при формировании архива можно изменить их для конкретного задания.","Це склад двійкового QR, а не відкритих підписів. Шаблон задає початкові значення; під час формування архіву їх можна змінити для конкретного завдання.","These are binary QR contents, not visible captions. The template provides defaults that can be overridden for each job."),
        "archive-data" => LArchive("Дополнительные подписи открыты даже при шифровании QR. Обезличивание их скрывает. Тип DATA, номер фрагмента и идентификатор стороны обязательны. Шапка и подвал общие.","Додаткові підписи відкриті навіть при шифруванні QR. Знеособлення їх приховує. Тип DATA, номер фрагмента й ідентифікатор боку обов’язкові. Шапка й колонтитул спільні.","Optional captions remain visible even with encrypted QR. Anonymization hides them. DATA type, fragment number and side identity are mandatory. Header and footer are shared.") + "\n\n" + ArchiveTemplateHint,
        "archive-printing" => LArchive("Раскладка и метки резки применяются к новому заданию. Оба типа карточек используют общую сетку шаблона.","Розкладка та позначки різання застосовуються до нового завдання. Обидва типи карток використовують спільну сітку шаблону.","Layout and cut guides apply to a new job. Both card types use the same template sheet grid."),
        _ => ArchiveTemplateHint
    };
}
