// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
namespace KatamariReroll.Host.Render;

// Keep Unity's size and colour runs in one shaping buffer for wrapping and bidi.
static class NativeRichText
{
    internal readonly record struct Span(string Text,int Size,Color? Ink);
    internal static List<Span> Sizes(string text,int baseSize,float pixelScale)
    {
        var result=new List<Span>();var sizes=new Stack<int>();int size=baseSize,start=0;
        Stack<Color?> colors=null;
        Color? ink=null;
        void Append(int end){if(end>start)result.Add(new(text.Substring(start,end-start),size,ink));}
        for(int i=0;i<text.Length;i++)
        {
            if(text[i]!='<')continue;int end=text.IndexOf('>',i+1);if(end<0)break;
            string tag=text.Substring(i+1,end-i-1).Trim();
            if(tag.StartsWith("size=",StringComparison.OrdinalIgnoreCase))
            {
                string value=tag.Substring(5).Trim().Trim('"','\'');
                if(!float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float parsed)||!float.IsFinite(parsed)||parsed<=0)continue;
                // Use the integer pixel size produced by the legacy generator,
                // with the same truncation as the untagged canvas font size.
                Append(i);sizes.Push(size);size=(int)Math.Clamp(parsed*pixelScale,1,4096);
            }
            else if(tag.Equals("/size",StringComparison.OrdinalIgnoreCase))
            {Append(i);size=sizes.Count>0?sizes.Pop():baseSize;}
            else if(tag.StartsWith("color=",StringComparison.OrdinalIgnoreCase))
            {
                Append(i);
                (colors??=new()).Push(ink);
                var invalid=new Color(-1,0,0);
                var parsed=Color.FromString(tag.Substring(6).Trim().Trim('"','\''),invalid);
                if(parsed!=invalid)ink=parsed;
            }
            else if(tag.Equals("/color",StringComparison.OrdinalIgnoreCase))
            {Append(i);ink=colors?.Count>0?colors.Pop():null;}
            else {Append(i);}
            i=end;start=end+1;
        }
        Append(text.Length);return result;
    }
}
