using Hotline.Economy;
using Hotline.UI.Toolkit;
using UnityEngine.UIElements;

namespace Hotline.UI
{
    /// <summary>Read-only view of heat, what's in the crypto wallet, and coin prices.</summary>
    internal static class HeatPage
    {
        public static void Build(VisualElement page)
        {
            var view = SharedWallet.View;
            if (view == null) { W.Label(page, "Waiting for the host's shared wallet."); return; }

            var box = W.Box(page);
            W.Heading(box, $"Team heat: {view.Heat:0} / 100");
            W.Bar(box, (float)(view.Heat / 100));
            W.Label(box, view.LastEvent);
            if (view.Warned) W.Note(box, "You've been warned. Any day you stay above 50 can end in a raid.");

            W.Note(page, "How heat works: crypto scams add heat, more for richer targets. Regular scams add none. " +
                "Heat drops a little every day on its own. Above 50 you get one warning; after that, each day above 50 risks a raid that seizes your whole wallet.");

            W.Space(page);
            W.Label(page, $"Day {view.Day} · {view.Headline}");
            var wallet = W.Box(page);
            double total = 0;
            foreach (var coin in Coin.All)
            {
                view.Holdings.TryGetValue(coin.Ticker, out double held);
                view.Prices.TryGetValue(coin.Ticker, out double price);
                total += held * price;
                W.Note(wallet, $"{coin.Name} ({coin.Ticker})  {Format.Money(price)}" +
                    (held > 0 ? $"   ·   holding {Format.Coins(held)} = {Format.Money(held * price)}" : ""));
            }
            W.FieldRow(wallet, "Team wallet value", Format.Money(total));

            if (CryptoPayouts.RecentEvents.Count > 0)
            {
                W.Heading(page, "Recent");
                foreach (var line in CryptoPayouts.RecentEvents) W.Note(page, "  " + line);
            }
        }
    }
}
