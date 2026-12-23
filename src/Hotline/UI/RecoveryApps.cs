using Hotline.Economy;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Hotline.UI.Toolkit;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hotline.UI
{
    internal static class RecoveryApps
    {
        public static void Install(Harmony harmony)
        {
            var build = AccessTools.Method(Native.Type("KolkataOsContentBuilder"), "BuildAppContent");
            if (build != null) harmony.Patch(build, prefix: new HarmonyMethod(typeof(RecoveryApps), nameof(BuildPrefix)));
        }

        private static bool BuildPrefix(object[] __args)
        {
            string id = Native.GetString(Native.Get(__args[0], "Definition"), "id");
            if (id != "glimmail-login" && id != "zoinbase-vault") return true;
            if (!(Native.Get(__args[0], "WindowContent") is VisualElement content)) return false;
            var root = content.Q("hotline-recovery-view");
            var presenter = root?.userData as Presenter;
            if (presenter == null)
            {
                content.Clear();
                presenter = new Presenter(content, id);
            }
            presenter.Bind(__args[5], __args[6], __args[9] as Action<string, string, string>);
            return false;
        }

        private sealed class Presenter
        {
            private readonly string id;
            private readonly bool glimmail;
            private readonly Label caller, status, checklist, subject, sender, body;
            private readonly TextField code, search;
            private readonly Button submit;
            private readonly TextField destination, amount;
            private readonly DropdownField asset;
            private readonly VisualElement transfer;
            private readonly Label portfolio;
            private readonly VisualElement assetBrowser,assetRows,assetDetails,review,recoverySummary;
            private readonly Label selectedName,selectedBalance,selectedValue,amountHint,reviewText;
            private readonly Button sendButton,confirmButton;
            private readonly Dictionary<string,Button> navigation=new Dictionary<string,Button>();
            private string exchangePage="Overview",portfolioKey,draftError;
            private bool transferPending, initializedPortfolio;
            private int editedAfterVersion=-1;
            private string mailFilter = "Inbox";
            private readonly HashSet<string> starred = new HashSet<string>();
            private readonly Button star;
            private readonly Label mailCount;
            private readonly VisualElement login, inbox, messages;
            private object victim, callState;
            private Action<string, string, string> verify;
            private string previousRaw, guid, selected, messagesKey;
            private readonly HashSet<string> readMail = new HashSet<string>();
            private int pendingVersion;
            private bool objectivesReady;
            private bool pending;
            private DateTime submittedAt;
            private InboxAccess.Snapshot snapshot;

            public Presenter(VisualElement content, string id)
            {
                this.id = id;
                glimmail = id == "glimmail-login";
                var root = new ScrollView { name = "hotline-recovery-view", userData = this };
                root.style.backgroundColor = glimmail ? AppTheme.Hex("#f6f8fc") : Color.white;
                root.style.flexGrow = 1;
                content.Add(root);
                var header=AppTheme.Row(root); AppTheme.Pad(header,16);
                AppTheme.Icon(header,id,34);
                AppTheme.Text(header,glimmail?"Glimmail":"zoinbase",25,glimmail?AppTheme.Ink:AppTheme.Blue,true).style.flexGrow=1;
                AppTheme.Text(header,glimmail?"MAIL":"ACCOUNT",11,AppTheme.Muted,true);
                var shell=AppTheme.Row(root); shell.style.alignItems=Align.FlexStart;
                var nav=new VisualElement(); nav.style.width=135; nav.style.flexShrink=0; AppTheme.Pad(nav,12); shell.Add(nav);
                AppTheme.Text(nav,glimmail?"MAILBOX":"WORKSPACE",10,AppTheme.Muted,true);
                if(glimmail) foreach(string folder in new[]{"Inbox","Unread","Starred"})
                { string f=folder; AppTheme.Button(nav,f,()=>{mailFilter=f;RenderMail();}); }
                else foreach(string page in new[]{"Overview","Assets","Recovery","Send"})
                { string target=page; navigation[page]=AppTheme.Button(nav,page,()=>{exchangePage=target;Refresh();}); }
                AppTheme.Text(nav,"HOTLINE",10,AppTheme.Muted);
                var main=new VisualElement(); main.style.flexGrow=1; main.style.minWidth=0; AppTheme.Pad(main,16); shell.Add(main);
                caller=AppTheme.Text(main,"Connect an active call",12,AppTheme.Muted);
                portfolio=AppTheme.Text(main,glimmail?"Account access":"Recover your account",28,AppTheme.Ink,true);
                var notes=new Foldout { text="Call checklist (optional)",value=false }; notes.style.color=AppTheme.Ink; main.Add(notes);
                checklist=AppTheme.Text(notes,"",12,AppTheme.Muted);
                assetBrowser=AppTheme.Box(main,Color.white,16,14);
                AppTheme.Text(assetBrowser,"Your assets",20,AppTheme.Ink,true);
                assetRows=new VisualElement();assetBrowser.Add(assetRows);
                assetDetails=AppTheme.Box(assetBrowser,AppTheme.Hex("#f5f8ff"),18,12);
                selectedName=AppTheme.Text(assetDetails,"Select an asset",20,AppTheme.Ink,true);
                selectedBalance=AppTheme.Text(assetDetails,"",19,AppTheme.Ink,true);
                selectedValue=AppTheme.Text(assetDetails,"",12,AppTheme.Muted);
                AppTheme.Button(assetDetails,"Send this asset",()=>{exchangePage="Send";Refresh();},true);
                login=AppTheme.Box(main,Color.white,20,14);
                login.style.maxWidth=520;
                AppTheme.Text(login,glimmail?"Verify it’s you":"Enter your recovery code",22,AppTheme.Ink,true);
                AppTheme.Text(login,glimmail?"Enter the 6-digit sign-in code the caller reads from their phone.":"Find the exchange receipts in Glimmail, then ask the caller to read the 12-digit code on their recovery card.",13,AppTheme.Muted);
                code=AppTheme.Field(login,glimmail?"6-digit code":"12-digit numeric code");
                code.maxLength=48;
                code.Q("unity-text-input").style.fontSize=22;
                code.RegisterValueChangedCallback(evt=>
                {
                    string digits=Digits(evt.newValue); int length=glimmail?6:12;
                    if(digits.Length>length)digits=digits.Substring(0,length);
                    if(digits!=evt.newValue)code.SetValueWithoutNotify(digits);
                    UpdateButton();
                });
                submit=AppTheme.Button(login,glimmail?"Sign in":"Recover account",Submit,true);
                code.RegisterCallback<KeyDownEvent>(evt=>{if((evt.keyCode==KeyCode.Return||evt.keyCode==KeyCode.KeypadEnter)&&submit.enabledSelf){Submit();evt.StopPropagation();}});
                recoverySummary=AppTheme.Box(main,AppTheme.Hex("#edf7ef"),20,14);
                AppTheme.Text(recoverySummary,"Account verified",22,AppTheme.Ink,true);
                AppTheme.Text(recoverySummary,"Recovery is complete. Browse the portfolio and transfer its assets to Genesis Wallet.",13,AppTheme.Muted);
                AppTheme.Button(recoverySummary,"View portfolio",()=>{exchangePage="Assets";Refresh();},true);
                transfer=AppTheme.Box(main,AppTheme.Hex("#f5f8ff"),20,14);
                transfer.style.maxWidth=520;
                AppTheme.Text(transfer,"Send crypto",24,AppTheme.Ink,true);
                AppTheme.Text(transfer,"Use the receipts to identify the asset. Copy its receiving address from the Genesis Wallet.",13,AppTheme.Muted);
                asset=new DropdownField("Asset",new List<string>{"BTCO","ETHO","DOHG","USDS"},0); transfer.Add(asset);
                amountHint=AppTheme.Text(transfer,"",15,AppTheme.Ink,true);
                var amountRow=AppTheme.Row(transfer);
                amount=AppTheme.Field(amountRow,"Amount");amount.style.flexGrow=1;
                AppTheme.Button(amountRow,"Max",()=>amount.value=TransferPresentation.Units(TransferPresentation.Available(snapshot,asset.value)));
                destination=AppTheme.Field(transfer,"Genesis receiving address");
                sendButton=AppTheme.Button(transfer,"Review transfer",ReviewTransfer,true);
                review=AppTheme.Box(transfer,Color.white,16,10);
                reviewText=AppTheme.Text(review,"",14,AppTheme.Ink);
                confirmButton=AppTheme.Button(review,"Confirm send",SendTransfer,true);
                AppTheme.Button(review,"Back to editing",()=>review.style.display=DisplayStyle.None);
                review.style.display=DisplayStyle.None;
                asset.RegisterValueChangedCallback(_=>{amount.SetValueWithoutNotify("");destination.SetValueWithoutNotify("");DraftChanged();portfolioKey=null;RenderPortfolio();});
                amount.RegisterValueChangedCallback(_=>DraftChanged());
                destination.RegisterValueChangedCallback(_=>DraftChanged());
                status=AppTheme.Text(main,"",12,AppTheme.Muted);
                if(glimmail)
                {
                    inbox=AppTheme.Box(main,Color.white,12,14);
                    var toolbar=AppTheme.Row(inbox);
                    search=AppTheme.Field(toolbar,"Search mail"); search.style.flexGrow=1;
                    search.RegisterValueChangedCallback(_=>RenderMail());
                    AppTheme.Button(toolbar,"Clear",()=>{search.SetValueWithoutNotify("");RenderMail();});
                    mailCount=AppTheme.Text(inbox,"",11,AppTheme.Muted);
                    var columns=AppTheme.Row(inbox); columns.style.alignItems=Align.Stretch;
                    messages=new VisualElement(); messages.style.width=Length.Percent(40); messages.style.minWidth=140; columns.Add(messages);
                    var reader=AppTheme.Box(columns,Color.white,18,10); reader.style.flexGrow=1; reader.style.minWidth=0;
                    subject=AppTheme.Text(reader,"Select a message",21,AppTheme.Ink,true);
                    sender=AppTheme.Text(reader,"",12,AppTheme.Muted);
                    star=AppTheme.Button(reader,"Star message",()=>{if(selected!=null){if(!starred.Add(selected))starred.Remove(selected);RenderMail();}});
                    body=AppTheme.Text(reader,"",14,AppTheme.Ink); body.style.marginTop=12;
                    root.RegisterCallback<GeometryChangedEvent>(evt=>
                    {
                        bool narrow=evt.newRect.width<740;
                        columns.style.flexDirection=narrow?FlexDirection.Column:FlexDirection.Row;
                        messages.style.width=Length.Percent(narrow?100:40);
                        nav.style.display=evt.newRect.width<530?DisplayStyle.None:DisplayStyle.Flex;
                    });
                }
                Refresh();
                root.schedule.Execute(Refresh).Every(300);
            }

            public void Bind(object victim, object callState, Action<string, string, string> verify)
            {
                this.victim = victim;
                this.callState = callState;
                this.verify = verify;
                Refresh();
            }

            private void Refresh()
            {
                string raw = Native.GetString(victim, "NetworkpublicUiStateJson") ?? "";
                if (raw != previousRaw)
                {
                    previousRaw = raw;
                    try { snapshot = raw.Length == 0 ? null : JsonConvert.DeserializeObject<InboxAccess.Envelope>(raw)?.hotlineInbox; }
                    catch (JsonException) { snapshot = null; }
                    if (guid != snapshot?.CallGuid)
                    {
                        guid = snapshot?.CallGuid;
                        code.SetValueWithoutNotify("");
                        search?.SetValueWithoutNotify("");
                        selected = messagesKey = null;
                        readMail.Clear();
                        starred.Clear();
                        destination?.SetValueWithoutNotify("");
                        amount?.SetValueWithoutNotify("");
                        pending = false;
                        transferPending=false;draftError=null;portfolioKey=null;exchangePage="Overview";initializedPortfolio=false;editedAfterVersion=-1;
                        review.style.display=DisplayStyle.None;
                    }
                    int response = (glimmail ? snapshot?.LoginVersion : snapshot?.RecoveryVersion) ?? 0;
                    if ((pending||transferPending) && response != pendingVersion)
                    {
                        pending=false;transferPending=false;
                        review.style.display=DisplayStyle.None;
                        if(!glimmail&&snapshot?.AccountRecovered==true&&exchangePage=="Overview")exchangePage="Assets";
                    }
                    if (glimmail && snapshot != null)
                    {
                        string key = JsonConvert.SerializeObject(snapshot.Messages);
                        if (key != messagesKey) { messagesKey = key; RenderMail(); }
                    }
                    RenderChecklist();
                    RenderPortfolio();
                }
                if ((pending||transferPending) && (DateTime.UtcNow - submittedAt).TotalSeconds > 8) { pending=false;transferPending=false; }
                bool unlocked = snapshot?.InboxUnlocked == true;
                bool completed = glimmail ? unlocked : snapshot?.TransferComplete == true;
                bool recovered = snapshot?.AccountRecovered == true;
                portfolio.text = glimmail ? (unlocked ? "Inbox" : "Account access") : recovered ? Format.Money(snapshot.CryptoBalance) + " available" : "Recover your account";
                recoverySummary.style.display=!glimmail&&recovered&&exchangePage=="Recovery"?DisplayStyle.Flex:DisplayStyle.None;
                assetDetails.style.display=exchangePage=="Assets"?DisplayStyle.Flex:DisplayStyle.None;
                assetBrowser.style.display=!glimmail&&recovered&&(exchangePage=="Overview"||exchangePage=="Assets")?DisplayStyle.Flex:DisplayStyle.None;
                transfer.style.display = !glimmail && recovered && !completed&&exchangePage=="Send" ? DisplayStyle.Flex : DisplayStyle.None;
                foreach(var link in navigation)link.Value.style.backgroundColor=link.Key==exchangePage?AppTheme.Hex("#dce8ff"):AppTheme.Hex("#f4f6fa");
                amountHint.text=TransferPresentation.Balance(snapshot,asset.value);
                sendButton.SetEnabled(recovered&&!completed&&!transferPending&&snapshot?.CallState=="Talking");
                confirmButton.SetEnabled(recovered&&!completed&&!transferPending&&snapshot?.CallState=="Talking");
                caller.text = snapshot == null ? "Connect an active call to use this app." : "Caller: " + snapshot.CallerName
                    + (!glimmail && unlocked && snapshot.HasCryptoAccount ? "  ·  Portfolio: " + Format.Money(snapshot.CryptoBalance) : "");
                login.style.display = completed || (!glimmail && recovered) ? DisplayStyle.None : DisplayStyle.Flex;
                if (inbox != null) inbox.style.display = unlocked ? DisplayStyle.Flex : DisplayStyle.None;
                string result=glimmail?snapshot?.LoginStatus:snapshot?.RecoveryStatus;
                string error=draftError??(!glimmail&&snapshot?.RecoveryVersion==editedAfterVersion?null:TransferPresentation.Error(result,snapshot,asset.value));
                status.text=error??(completed?(glimmail?"Signed in.":"Portfolio transferred to Genesis Wallet.")
                    :pending||transferPending?"Waiting for server confirmation…"
                    :snapshot==null?"Connect an active call to use this app."
                    :snapshot.CallState!="Talking"?"Answer a call to continue."
                    :!glimmail&&!unlocked?"Unlock Glimmail during this call first."
                    :!glimmail&&!snapshot.HasCryptoAccount?"This caller has no Zoinbase account."
                    :!glimmail&&recovered?"Select an asset to view its balance, or open Send to transfer it."
                    :(glimmail?!snapshot.LoginReady:!snapshot.RecoveryReady)?"Ask the caller to read their code aloud."
                    :"Enter the spoken code to continue.");
                status.style.color=error==null?AppTheme.Muted:AppTheme.Hex("#b3261e");
                UpdateButton();
            }

            private void UpdateButton()
            {
                if (submit == null) return;
                submit.SetEnabled(TransferPresentation.CanSubmitCode(snapshot,glimmail,code.value,verify!=null,pending));
            }

            private void Submit()
            {
                if (snapshot == null || verify == null || pending || !submit.enabledSelf || !InboxAccess.IsDigits(code.value, glimmail ? 6 : 12)) return;
                // The server rechecks ownership, per-call prerequisites and the generated value.
                pending = true;
                submittedAt = DateTime.UtcNow;
                pendingVersion = glimmail ? snapshot.LoginVersion : snapshot.RecoveryVersion;
                verify(FictionalDisclosures.CompletionSource(id), glimmail ? FictionalDisclosures.GlimmailCode : FictionalDisclosures.ZoinbaseCode, code.value);
                Refresh();
            }

            private void DraftChanged()
            {
                draftError=null;
                editedAfterVersion=snapshot?.RecoveryVersion??-1;
                review.style.display=DisplayStyle.None;
                amountHint.text=TransferPresentation.Balance(snapshot,asset.value);
            }

            private void RenderPortfolio()
            {
                if(glimmail)return;
                if(!initializedPortfolio&&snapshot?.PortfolioHoldings!=null&&snapshot.PortfolioHoldings.Count>0)
                {
                    foreach(var holding in snapshot.PortfolioHoldings){asset.SetValueWithoutNotify(holding.Key);break;}
                    initializedPortfolio=true;
                }
                string key=JsonConvert.SerializeObject(snapshot?.PortfolioHoldings)+JsonConvert.SerializeObject(snapshot?.CryptoHoldings)+asset.value;
                if(key!=portfolioKey)
                {
                    portfolioKey=key;assetRows.Clear();
                    foreach(var holding in TransferPresentation.Rows(snapshot))
                    {
                        string ticker=holding.Ticker;
                        var button=AppTheme.Button(assetRows,"",()=>{asset.value=ticker;exchangePage="Assets";Refresh();});
                        button.style.backgroundColor=ticker==asset.value?AppTheme.Hex("#eaf0ff"):AppTheme.Hex("#f7f9fc");
                        var row=AppTheme.Row(button);row.style.width=Length.Percent(100);
                        AppTheme.Icon(row,ticker.ToLowerInvariant(),32);
                        AppTheme.Text(row,holding.Name+" ("+ticker+")",14,AppTheme.Ink,true).style.flexGrow=1;
                        AppTheme.Text(row,holding.Sent?"Transferred":"Available: "+TransferPresentation.Units(holding.Available)+"\n"+Format.Money(holding.Available*holding.Price),13,AppTheme.Ink);
                    }
                }
                selectedName.text=Coin.ByTicker(asset.value)?.Name??asset.value;
                selectedBalance.text=TransferPresentation.Balance(snapshot,asset.value);
                double price=0;snapshot?.Prices?.TryGetValue(asset.value,out price);
                selectedValue.text="Value: "+Format.Money(TransferPresentation.Available(snapshot,asset.value)*price)+"  •  Unit price: "+Format.Money(price);
            }

            private void ReviewTransfer()
            {
                if(snapshot?.AccountRecovered!=true||transferPending)return;
                draftError=TransferPresentation.Error(ManualTransfers.ValidationStatus(asset.value,amount.value.Trim(),destination.value.Trim(),snapshot.CryptoHoldings,SharedWallet.View?.Addresses),snapshot,asset.value);
                if(draftError!=null){Refresh();return;}
                reviewText.text="Send "+amount.value.Trim()+" "+asset.value+" to Genesis Wallet?\nDestination: "+destination.value.Trim();
                review.style.display=DisplayStyle.Flex;
            }

            private void SendTransfer()
            {
                if(snapshot?.AccountRecovered!=true||snapshot.TransferComplete||verify==null||transferPending||snapshot.CallState!="Talking")return;
                string input="SEND|"+asset.value+"|"+amount.value.Trim()+"|"+destination.value.Trim();
                if(input.Length>128){draftError="Check the amount and destination address.";Refresh();return;}
                transferPending=true;submittedAt=DateTime.UtcNow;pendingVersion=snapshot.RecoveryVersion;draftError=null;
                verify(FictionalDisclosures.CompletionSource(id),FictionalDisclosures.ZoinbaseCode,input);
                Refresh();
            }

            private void RenderChecklist()
            {
                var done = new HashSet<string>();
                if (Native.Get(callState, "conversationScams") is IEnumerable states)
                    foreach (var state in states)
                        if (Native.GetString(state, "id") == id && Native.Get(state, "completedObjectives") is IEnumerable objectives)
                            foreach (var objective in objectives) if (objective is string value) done.Add(value);
                var text = new StringBuilder();
                var pack = ScamRegistry.FindById(id);
                objectivesReady = pack != null;
                if (pack != null) foreach (var objective in pack.objectives)
                {
                    if (objective.final && objective.prerequisites != null)
                        foreach (string prerequisite in objective.prerequisites) objectivesReady &= done.Contains(prerequisite);
                    if (!objective.optional && !objective.final) text.Append(done.Contains(objective.id) ? "✓ " : "○ ").AppendLine(objective.text);
                }
                checklist.text = text.ToString();
            }

            private void RenderMail()
            {
                if (messages == null) return;
                messages.Clear();
                string query = search?.value?.Trim() ?? "";
                InboxAccess.Mail first = null, current = null;
                var visible = new List<InboxAccess.Mail>();
                foreach (var mail in snapshot?.Messages ?? Array.Empty<InboxAccess.Mail>())
                {
                    if (mailFilter == "Unread" && readMail.Contains(mail.Id)) continue;
                    if (mailFilter == "Starred" && !starred.Contains(mail.Id)) continue;
                    if (query.Length > 0 && (mail.From + " " + mail.Subject + " " + mail.Body).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (first == null) first = mail;
                    if (mail.Id == selected) current = mail;
                    visible.Add(mail);
                }
                current = current ?? first;
                selected = current?.Id;
                if (selected != null) readMail.Add(selected);
                foreach (var mail in visible)
                {
                    var item = mail;
                    var button = AppTheme.Button(messages, (readMail.Contains(mail.Id) ? "" : "● ") + mail.Subject + "\n" + mail.From, () => { selected = item.Id; RenderMail(); });
                    button.style.whiteSpace = WhiteSpace.Normal;
                    button.style.unityTextAlign = TextAnchor.MiddleLeft;
                    button.style.backgroundColor = mail.Id == selected ? AppTheme.Hex("#dce8ff") : readMail.Contains(mail.Id) ? AppTheme.Hex("#f2f5fa") : Color.white;
                    button.style.color = AppTheme.Ink;
                    button.style.unityFontStyleAndWeight = readMail.Contains(mail.Id) ? FontStyle.Normal : FontStyle.Bold;
                }
                int total = snapshot?.Messages?.Length ?? 0;
                mailCount.text = visible.Count + " of " + total + " messages  ·  " + Math.Max(0, total - readMail.Count) + " unread";
                subject.text = current?.Subject ?? "No matching messages";
                sender.text = current == null ? "" : "From: " + current.From;
                body.text = current?.Body ?? "Try another search or mailbox.";
                star.text = selected != null && starred.Contains(selected) ? "Unstar message" : "Star message";
                star.SetEnabled(selected != null);
            }

            private static string Digits(string value)
            {
                var result = new StringBuilder();
                foreach (char c in value ?? "") if (c >= '0' && c <= '9') result.Append(c);
                return result.ToString();
            }
        }
    }
}
