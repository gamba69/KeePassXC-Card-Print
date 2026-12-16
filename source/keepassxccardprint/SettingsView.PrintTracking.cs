using Avalonia.Interactivity;
using KeePassXCCardPrint.ViewModels;

namespace KeePassXCCardPrint;

public partial class SettingsView
{
    private async void OnManagePrintTracking(object? sender, RoutedEventArgs e)
    {
        if (sender is not Avalonia.Controls.Button { CommandParameter: string action } ||
            DataContext is not ShellViewModel vm || !vm.PrintManagementEnabled || vm.PrintManagementVault is not { } snapshot || Owner is not { } owner) return;
        string message = action switch
        {
            "import" => L("Подтвердите, что старый журнал относится именно к открытой базе. Будут перенесены только совпадающие UUID без существующего учёта; даты и счётчики не восстанавливаются из журнала.",
                "Підтвердьте, що старий журнал належить саме відкритій базі. Будуть перенесені лише збіжні UUID без наявного обліку; дати та лічильники не відновлюються з журналу.",
                "Confirm the legacy journal belongs to this open database. Only matching UUIDs without existing tracking are imported; dates and counts are not inferred from history."),
            "clear" => L("Удалить весь учёт обычных и архивных карточек только из открытой KDBX? Парольные записи и бумажные карточки не изменятся. Резервная копия может содержать прежний учёт. Старый импорт будет запрещён.",
                "Видалити весь облік звичайних та архівних карток лише з відкритої KDBX? Записи паролів і паперові картки не зміняться. Резервна копія може містити попередній облік. Старий імпорт буде заборонено.",
                "Remove all ordinary and archive tracking from the open KDBX only? Password entries and paper cards are unchanged. The backup may contain previous tracking. Legacy import will be blocked."),
            "discard" => L("Отменить несохранённое изменение учёта? При аварийном резервировании предыдущее готовое изменение будет сохранено. Печать повторена не будет.",
                "Скасувати незбережену зміну обліку? За аварійного резервування попередня готова зміна буде збережена. Друк не повторюватиметься.",
                "Discard the unsaved tracking change? For an interrupted reservation the earlier ready change is retained. No output will be repeated."),
            "accept" => L("Сохранить только зафиксированные наблюдения последнего задания? Неподтверждённые стороны останутся неподтверждёнными. Печать повторена не будет.",
                "Зберегти лише зафіксовані спостереження останнього завдання? Непідтверджені сторони залишаться непідтвердженими. Друк не повторюватиметься.",
                "Keep only the recorded observations of the interrupted job? Unconfirmed faces remain unconfirmed. No output will be repeated."),
            _ => ""
        };
        string label = action switch { "import" => vm.PrintManagementImport, "clear" => vm.PrintManagementClear, "discard" => vm.PrintManagementDiscard, "accept" => vm.PrintManagementAccept, _ => vm.PrintManagementRetry };
        if (message.Length != 0 && !await AppConfirmations.AskAsync(owner, vm.PrintManagementTitle, message, label, action is "clear" or "discard", "check")) return;
        await vm.ManagePrintDataAsync(action, snapshot);
    }
}
