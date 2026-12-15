using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Rendering;

internal sealed class ArchiveTemplateSampleSession : IDisposable
{
    private readonly KpcPrintPlan _plan;
    private readonly CardAppearance _appearance;
    private readonly IReadOnlyList<CardPrintSheet> _sheets;
    internal int CardCount=>_plan.Cards.Count;
    internal int PageCount=>_sheets.Count;
    internal int SheetCount=>_sheets.Count(s=>!s.Reverse);
    internal bool Duplex=>_plan.Duplex;
    internal bool CanShowSheet=>PageCount>0;

    private ArchiveTemplateSampleSession(KpcPrintPlan plan,CardAppearance appearance,IReadOnlyList<CardPrintSheet> sheets)
    { _plan=plan;_appearance=appearance;_sheets=sheets; }

    internal static ArchiveTemplateSampleSession Build(CardAppearance appearance,int density,IReadOnlyDictionary<string,FieldRule> mapping,
        PaperGeometry paper,bool shortEdge,int firstSlot,CancellationToken token)
    {
        var plan=ArchiveTemplateSample.Build(appearance,density,token,mapping);
        try
        {
            IReadOnlyList<CardPrintSheet> sheets;
            try { sheets=PrintDocumentPipeline.Plan(plan.Cards,appearance,paper,shortEdge,firstSheetSlot:firstSlot); }
            catch(InvalidOperationException) { sheets=[]; } // card view still works for an invalid sheet layout
            token.ThrowIfCancellationRequested();
            return new(plan,appearance,sheets);
        }
        catch { plan.Dispose();throw; }
    }

    internal IDisposable Borrow()=>_plan.Borrow();
    public void Dispose()=>_plan.Dispose();

    internal CardPreviewPosition Resolve(CardPreviewPosition requested)=>
        CardPreviewNavigation.Resolve(requested,CardCount,Duplex,_sheets);
    internal bool CanStep(CardPreviewPosition position,int direction)=>
        CardPreviewNavigation.CanStep(position,direction,CardCount,Duplex,_sheets);
    internal CardPreviewPosition Step(CardPreviewPosition position,int direction)=>
        CardPreviewNavigation.Step(position,direction,CardCount,Duplex,_sheets);
    internal int SheetNumber(CardPreviewPosition position)=>_sheets[position.Page].SheetNumber;
    internal SkiaPreviewScene Render(CardPreviewPosition position,CancellationToken token)=>
        CardPreviewNavigation.Render(position,_plan.Cards,_sheets,_appearance,token);
}
