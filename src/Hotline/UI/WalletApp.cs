using System;
using HarmonyLib;
using Hotline.Economy;
using Hotline.UI.Toolkit;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hotline.UI
{
    internal static class WalletApp
    {
        public const string AppId = "hotline-wallet";

        public static void Install(Harmony harmony)
        {
            var type = Native.Type("KolkataOsContentBuilder");
            var build = type == null ? null : AccessTools.Method(type, "BuildAppContent");
            if (build == null) { Mod.Log?.LogWarning("Wallet app content hook unavailable."); return; }
            harmony.Patch(build, prefix: new HarmonyMethod(typeof(WalletApp), nameof(BuildPrefix)));
        }

        public static object Definition(object template)
        {
            var app = Native.Clone(template);
            Native.Set(app, "id", AppId);
            Native.Set(app, "title", "Genesis Wallet");
            Native.Set(app, "contentType", "hotlineWallet");
            Native.Set(app,"windowWidth",800f);
            Native.Set(app,"windowHeight",640f);
            Native.Set(app,"minWindowWidth",480f);
            Native.Set(app, "accentColor", "#6D28D9");
            Native.Set(app, "showOnDesktop", true);
            Native.Set(app, "desktopHiddenByDefault", false);
            Native.Set(app, "lobbyOnly", false);
            Native.Set(app, "pinned", true);
            Native.Set(app, "playerPrefsKey", "Hotline.Wallet");
            var access = Native.Clone(Native.Get(template, "access"));
            if (access != null)
            {
                Native.Set(access, "mode", "default");
                Native.Set(access, "productId", null);
                Native.Set(access, "unlockDay", 1);
            }
            Native.Set(app, "access", access);
            Native.Set(app, "content", null);
            AppBranding.Apply(app, AppId);
            return app;
        }

        private static bool BuildPrefix(object[] __args)
        {
            var app = __args[0];
            if (Native.GetString(Native.Get(app, "Definition"), "id") != AppId) return true;
            if (!(Native.Get(app, "WindowContent") is VisualElement content)) return false;
            if (content.Q("hotline-wallet-view") != null) return false;
            content.Clear();
            var root = new ScrollView { name = "hotline-wallet-view" };
            root.style.backgroundColor=AppTheme.Night; root.style.flexGrow=1;
            AppTheme.Pad(root,22); content.Add(root);
            var header=AppTheme.Row(root);
            AppTheme.Icon(header,"hotline-wallet",38);
            AppTheme.Text(header,"Genesis Wallet",22,Color.white,true).style.flexGrow=1;
            AppTheme.Text(header,"TEAM PORTFOLIO",10,AppTheme.Pale,true);
            var shell=AppTheme.Row(root);shell.style.alignItems=Align.FlexStart;
            var nav=new VisualElement();nav.style.width=125;nav.style.flexShrink=0;AppTheme.Pad(nav,8);shell.Add(nav);
            var main=new VisualElement();main.style.flexGrow=1;main.style.minWidth=0;shell.Add(main);
            var portfolioPanel=new VisualElement();main.Add(portfolioPanel);
            VisualElement receive=null,activity=null;
            string page="Portfolio";
            Action showPage=()=>
            {
                portfolioPanel.style.display=page=="Portfolio"?DisplayStyle.Flex:DisplayStyle.None;
                if(receive!=null)receive.style.display=page=="Receive"?DisplayStyle.Flex:DisplayStyle.None;
                if(activity!=null)activity.style.display=page=="Activity"?DisplayStyle.Flex:DisplayStyle.None;
            };
            AppTheme.Button(nav,"Portfolio",()=>{page="Portfolio";showPage();},false,true);
            AppTheme.Button(nav,"Receive",()=>{page="Receive";showPage();},true,true);
            AppTheme.Button(nav,"Activity",()=>{page="Activity";showPage();},false,true);
            var hero=AppTheme.Box(portfolioPanel,AppTheme.CardBg,24,18);
            AppTheme.Text(hero,"TOTAL BALANCE",11,AppTheme.Pale,true);
            var total=AppTheme.Text(hero,"Connecting…",40,Color.white,true);
            var status=AppTheme.Text(hero,"",12,AppTheme.Pale);
            var allocation=AppTheme.Row(hero); allocation.style.height=8;
            var bars=new VisualElement[Coin.All.Length];
            var colors=new[]{AppTheme.Hex("#f6a52e"),AppTheme.Hex("#8e9bff"),AppTheme.Hex("#c8a85d"),AppTheme.Hex("#20b9a0")};
            for(int i=0;i<bars.Length;i++){bars[i]=new VisualElement();bars[i].style.height=8;bars[i].style.backgroundColor=colors[i];allocation.Add(bars[i]);}
            AppTheme.Text(portfolioPanel,"Your assets",19,Color.white,true).style.marginTop=20;
            var prices=new Label[Coin.All.Length];
            var rows=new Button[Coin.All.Length];
            int selected=0, previous=int.MinValue;
            for(int i=0;i<Coin.All.Length;i++)
            {
                int index=i;
                rows[i]=AppTheme.Button(portfolioPanel,"",()=>{selected=index;previous=int.MinValue;page="Receive";showPage();},false,true);
                var row=AppTheme.Row(rows[i]);
                AppTheme.Icon(row,Coin.All[i].Ticker.ToLowerInvariant(),30);
                AppTheme.Text(row,Coin.All[i].Name+"  "+Coin.All[i].Ticker,14,Color.white,true).style.flexGrow=1;
                prices[i]=AppTheme.Text(row,"",13,AppTheme.Pale);
            }
            receive=AppTheme.Box(main,AppTheme.CardBg,20,14); receive.style.display=DisplayStyle.None;
            var coinTitle=AppTheme.Text(receive,"Receive",22,Color.white,true);
            AppTheme.Text(receive,"Copy this in-game address into Zoinbase. Each coin has its own address.",12,AppTheme.Pale);
            var address=AppTheme.Field(receive,"Receiving address",true);address.isReadOnly=true;
            var copy=AppTheme.Button(receive,"Copy address",()=>{if(!string.IsNullOrEmpty(address.value)){GUIUtility.systemCopyBuffer=address.value;}},true,true);
            AppTheme.Text(root,"Shared team wallet • Crypto transfers increase investigation heat.",11,AppTheme.Pale).style.marginTop=14;
            var selectors=AppTheme.Row(receive);
            for(int i=0;i<Coin.All.Length;i++)
            {int index=i;AppTheme.Button(selectors,Coin.All[i].Ticker,()=>{selected=index;previous=int.MinValue;},false,true);}
            activity=AppTheme.Box(main,AppTheme.CardBg,20,14);activity.style.display=DisplayStyle.None;
            AppTheme.Text(activity,"Recent activity",22,Color.white,true);
            var activityText=AppTheme.Text(activity,"No transfers yet.",13,AppTheme.Pale);
            AppTheme.Button(activity,"Back to portfolio",()=>{page="Portfolio";showPage();},false,true);
            bool wasGuest=false;
            Action refresh=()=>
            {
                bool guest=SharedWallet.IsGuest;
                int revision=guest?SharedWallet.ViewRevision:CryptoBank.Instance?.Revision??-1;
                if(revision==previous&&guest==wasGuest)return;
                previous=revision;wasGuest=guest;
                var view=SharedWallet.View;
                if(view==null){total.text="Waiting for host…";return;}
                double value=0;
                var values=new double[Coin.All.Length];
                for(int i=0;i<Coin.All.Length;i++)
                {
                    var coin=Coin.All[i]; view.Holdings.TryGetValue(coin.Ticker,out double held);view.Prices.TryGetValue(coin.Ticker,out double price);
                    values[i]=held*price;value+=values[i];
                    prices[i].text=Format.Money(values[i])+"  /  "+held.ToString("0.########")+" "+coin.Ticker+"\nPrice "+Format.Money(price);
                    rows[i].style.backgroundColor=i==selected?AppTheme.Hex("#343053"):AppTheme.CardBg;
                }
                for(int i=0;i<bars.Length;i++)bars[i].style.width=Length.Percent(value>0?(float)(100*values[i]/value):25);
                total.text=Format.Money(value);
                status.text="Day "+view.Day+"   •   Heat "+view.Heat.ToString("0")+" / 100\n"+view.LastEvent;
                activityText.text=view.RecentActivity!=null&&view.RecentActivity.Length>0?string.Join("\n\n",view.RecentActivity):"No transfers yet.";
                string ticker=Coin.All[selected].Ticker;
                coinTitle.text="Receive "+Coin.All[selected].Name;
                address.SetValueWithoutNotify(view.Addresses!=null&&view.Addresses.TryGetValue(ticker,out string walletAddress)?walletAddress:"");
                copy.SetEnabled(!string.IsNullOrEmpty(address.value));
            };
            root.RegisterCallback<GeometryChangedEvent>(evt=>{nav.style.width=evt.newRect.width<600?100:125;});
            refresh();root.schedule.Execute(refresh).Every(500);
            return false;
        }
    }
}
