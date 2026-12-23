using System.Collections.Generic;
using System.Globalization;
using Hotline.Economy;

namespace Hotline.UI
{
    internal static class TransferPresentation
    {
        internal sealed class AssetRow
        {
            public string Ticker, Name;
            public double Original, Available, Price;
            public bool Sent => Available <= 0;
        }
        internal static AssetRow[] Rows(InboxAccess.Snapshot snapshot)
        {
            var result=new List<AssetRow>();
            if(snapshot?.PortfolioHoldings==null)return result.ToArray();
            foreach(var coin in Coin.All)
                if(snapshot.PortfolioHoldings.TryGetValue(coin.Ticker,out double original))
                {
                    double available=0,price=0;
                    snapshot.CryptoHoldings?.TryGetValue(coin.Ticker,out available);
                    snapshot.Prices?.TryGetValue(coin.Ticker,out price);
                    result.Add(new AssetRow{Ticker=coin.Ticker,Name=coin.Name,Original=original,Available=available,Price=price});
                }
            return result.ToArray();
        }
        internal static double Available(InboxAccess.Snapshot snapshot,string ticker) => snapshot?.CryptoHoldings!=null&&ticker!=null&&snapshot.CryptoHoldings.TryGetValue(ticker,out double amount)?amount:0;
        internal static string Units(double amount) => amount.ToString("0.########",CultureInfo.InvariantCulture);
        internal static string Balance(InboxAccess.Snapshot snapshot,string ticker) => "Available: "+Units(Available(snapshot,ticker))+" "+ticker;
        internal static string Error(string status,InboxAccess.Snapshot snapshot,string ticker)
        {
            switch(status)
            {
                case "invalid_amount":return "Enter the full available amount. "+Balance(snapshot,ticker)+". You can use Max.";
                case "wrong_address":return "This destination does not match the selected coin. Copy its Receive address from Genesis Wallet.";
                case "wrong_asset":return "Choose a coin that still has an available balance in this caller’s portfolio.";
                case "invalid_transfer":return "Check the selected coin, amount and Genesis receiving address.";
                case "mismatch":return "That recovery code does not match. Check the digits and try again.";
                default:return null;
            }
        }
        internal static bool CanSubmitCode(InboxAccess.Snapshot s,bool mail,string code,bool callback,bool pending)
        {
            return s!=null&&s.CallState=="Talking"&&callback&&!pending&&InboxAccess.IsDigits(code,mail?6:12)
                &&(mail?s.LoginReady&&!s.InboxUnlocked:s.InboxUnlocked&&s.HasCryptoAccount&&s.RecoveryReady&&!s.AccountRecovered&&!s.TransferComplete);
        }
    }
}
