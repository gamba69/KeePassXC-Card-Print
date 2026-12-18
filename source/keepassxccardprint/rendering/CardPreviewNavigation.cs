using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Rendering;

// Identical card/face/sheet navigation for all physical card plans. The caller
// owns the plan, cursor and lease; synthetic preview never borrows real data.
internal readonly record struct CardPreviewPosition(int Card,bool Back,bool Sheet,int Page=0);

internal static class CardPreviewNavigation
{
    // Archive parts identify a record and fragment independently of the physical
    // card index. Repartitioning may move a fragment from the front to the back
    // or vice versa. Preserve that record (nearest remaining fragment if needed).
    internal static CardPreviewPosition? FindArchiveFace(IReadOnlyList<PhysicalCard> cards,Guid recordId,int fragment,bool duplex)
    {
        CardPreviewPosition? best=null;
        int distance=int.MaxValue;
        for(int i=0;i<cards.Count;i++)
        {
            var card=cards[i];
            if(!card.IsArchive)continue;
            void Consider(CardPart part,bool back)
            {
                if(part.Record.Uuid!=recordId)return;
                int delta=Math.Abs(part.Number-fragment);
                if(delta<distance){distance=delta;best=new CardPreviewPosition(i,back,false);}
            }
            Consider(card.Front,false);
            if(duplex && card.Continuation is { } reverse)Consider(reverse,true);
            if(distance==0)break;
        }
        return best;
    }

    internal static CardPreviewPosition Resolve(CardPreviewPosition requested,int cardCount,bool duplex,IReadOnlyList<CardPrintSheet> sheets)
    {
        if(cardCount==0)return default;
        int card=Math.Clamp(requested.Card,0,cardCount-1);
        bool back=requested.Back && duplex;
        for(int i=0;i<sheets.Count;i++)
            if(sheets[i].Reverse==back && sheets[i].Slots.Any(s=>s.CardIndex==card))
                return new(card,back,requested.Sheet,i);
        return new(card,back,false);
    }
    internal static bool CanStep(CardPreviewPosition position,int direction,int cardCount,bool duplex,IReadOnlyList<CardPrintSheet> sheets)=>
        cardCount>0 && (direction is -1 or 1) && (position.Sheet
            ? position.Page+direction>=0 && position.Page+direction<sheets.Count
            : CardPreviewSequence.CanStep(cardCount,position.Card,position.Back,duplex,direction));
    internal static CardPreviewPosition Step(CardPreviewPosition position,int direction,int cardCount,bool duplex,IReadOnlyList<CardPrintSheet> sheets)
    {
        if(!CanStep(position,direction,cardCount,duplex,sheets))return position;
        if(position.Sheet)
        {
            int next=position.Page+direction;
            var page=sheets[next];
            return new(page.Slots.Count==0?position.Card:page.Slots[0].CardIndex,page.Reverse,true,next);
        }
        var (card,back)=CardPreviewSequence.At(CardPreviewSequence.Position(position.Card,position.Back,duplex)+direction,duplex);
        return Resolve(new(card,back,false),cardCount,duplex,sheets);
    }
    internal static SkiaPreviewScene Render(CardPreviewPosition position,IReadOnlyList<PhysicalCard> cards,
        IReadOnlyList<CardPrintSheet> sheets,CardAppearance appearance,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return position.Sheet
            ? PrintDocumentPipeline.RecordSheet(sheets[position.Page],appearance,token)
            : CardSkiaRenderer.Record(cards[position.Card],appearance,position.Back);
    }
}
