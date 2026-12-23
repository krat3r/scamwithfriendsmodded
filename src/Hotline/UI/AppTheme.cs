using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hotline.UI
{
    internal static class AppTheme
    {
        public static readonly Color Ink = Hex("#17212f"), Muted = Hex("#687386"), Blue = Hex("#1652f0"), Line = Hex("#e5e9f0");
        public static readonly Color Night = Hex("#121326"), CardBg = Hex("#202238"), Pale = Hex("#a8acc5"), Purple = Hex("#815bff");
        private static readonly Dictionary<string, Texture2D> icons = new Dictionary<string, Texture2D>();
        public static Color Hex(string value) { ColorUtility.TryParseHtmlString(value, out var c); return c; }
        public static void Pad(VisualElement v, int n) { v.style.paddingLeft = v.style.paddingRight = v.style.paddingTop = v.style.paddingBottom = n; }
        public static void Round(VisualElement v, int n) { v.style.borderTopLeftRadius = v.style.borderTopRightRadius = v.style.borderBottomLeftRadius = v.style.borderBottomRightRadius = n; }
        public static VisualElement Box(VisualElement parent, Color bg, int pad = 18, int radius = 12)
        { var v = new VisualElement(); v.style.backgroundColor = bg; Pad(v,pad); Round(v,radius); parent.Add(v); return v; }
        public static VisualElement Row(VisualElement parent)
        { var v = new VisualElement(); v.style.flexDirection = FlexDirection.Row; v.style.alignItems = Align.Center; v.style.width=Length.Percent(100); parent.Add(v); return v; }
        public static Label Text(VisualElement parent, string text, int size = 13, Color? color = null, bool bold = false)
        { var v = new Label(text); v.enableRichText=false; v.style.fontSize=size; v.style.color=color??Ink; v.style.whiteSpace=WhiteSpace.Normal; v.style.unityFontStyleAndWeight=bold?FontStyle.Bold:FontStyle.Normal; v.style.marginBottom=6; parent.Add(v); return v; }
        public static Button Button(VisualElement parent, string title, Action action, bool primary = false, bool dark = false)
        { var b=new Button(action) { text=title }; b.style.backgroundColor=primary?(dark?Purple:Blue):(dark?CardBg:Hex("#eef2f8")); b.style.color=primary||dark?Color.white:Ink; b.style.borderTopWidth=b.style.borderBottomWidth=b.style.borderLeftWidth=b.style.borderRightWidth=0; Pad(b,10); Round(b,8); b.style.whiteSpace=WhiteSpace.Normal; b.style.marginBottom=6; parent.Add(b); return b; }
        public static TextField Field(VisualElement parent, string label, bool dark = false)
        { var f = new TextField(label); f.style.color=dark?Color.white:Ink; f.style.marginBottom=10; f.style.minHeight=38; var input=f.Q("unity-text-input"); if(input!=null){ input.style.backgroundColor=dark?Night:Color.white; input.style.color=dark?Color.white:Ink; Pad(input,10); Round(input,8); } parent.Add(f); return f; }
        public static Image Icon(VisualElement parent, string id, int size=32)
        { var v=new Image(); v.style.width=v.style.height=size; v.style.flexShrink=0; v.style.marginRight=10; if(!icons.TryGetValue(id,out var tex)){ string path=Path.Combine(Path.GetDirectoryName(typeof(AppTheme).Assembly.Location),"Assets",id+".png"); if(File.Exists(path)){tex=new Texture2D(2,2);typeof(ImageConversion).GetMethod("LoadImage", new[]{typeof(Texture2D),typeof(byte[]),typeof(bool)}).Invoke(null,new object[]{tex,File.ReadAllBytes(path),true});icons[id]=tex;} } if(tex!=null)v.image=tex; parent.Add(v); return v; }
    }
}
