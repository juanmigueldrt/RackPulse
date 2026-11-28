import re, json
SEG="Segoe UI Variable"; MONO="Consolas"; ICO="Segoe Fluent Icons"
T={
 "dark":dict(canvas="#13151A",surface="#1C1F26",hover="#232731",elev="#252932",border="#2E333D",accent="#006FFF",accentH="#005FDB",accentP="#004FB8",on="#FFFFFF",up="#00C853",poe="#FFAB00",free="#5C6470",text="#F2F4F7",text2="#9AA2AF",down="#FF5C5C",face="#252932",hole="#0E1014",rail="#0E1014",shadow="#00000080"),
 "light":dict(canvas="#F4F5F7",surface="#FFFFFF",hover="#EEF0F4",elev="#FFFFFF",border="#DFE2E8",accent="#006FFF",accentH="#005FDB",accentP="#004FB8",on="#FFFFFF",up="#00A846",poe="#E09600",free="#A0A7B2",text="#13151A",text2="#5C6470",down="#D93636",face="#EEF0F4",hole="#FFFFFF",rail="#C9CED6",shadow="#00000024"),
}
ICONS={
"Rack":"M4,1 H16 V19 H4 Z M5.5,2.5 H14.5 V17.5 H5.5 Z M5.5,5 H14.5 V6.5 H5.5 Z M5.5,9 H14.5 V10.5 H5.5 Z M5.5,13 H14.5 V14.5 H5.5 Z",
"Switch":"M1,6 H19 V14 H1 Z M2.5,7.5 H17.5 V12.5 H2.5 Z M4,9 H6 V11 H4 Z M7,9 H9 V11 H7 Z M10,9 H12 V11 H10 Z M13,9 H15 V11 H13 Z",
"PatchPanel":"M1,4 H19 V16 H1 Z M2.5,5.5 H17.5 V14.5 H2.5 Z M3,7 H17 V8.5 H3 Z M3,10.5 H4.5 V12 H3 Z M5,10.5 H6.5 V12 H5 Z M7,10.5 H8.5 V12 H7 Z M9,10.5 H10.5 V12 H9 Z M11,10.5 H12.5 V12 H11 Z M13,10.5 H14.5 V12 H13 Z M15,10.5 H16.5 V12 H15 Z",
"Router":"M2,9 H18 V16 H2 Z M3.5,10.5 H16.5 V14.5 H3.5 Z M5,3.5 H6.5 V9 H5 Z M4.5,2 H7 V3.5 H4.5 Z M13.5,3.5 H15 V9 H13.5 Z M13,2 H15.5 V3.5 H13 Z M5,12 H6.5 V13.5 H5 Z M8,12 H9.5 V13.5 H8 Z M11,12 H12.5 V13.5 H11 Z M14,12 H15.5 V13.5 H14 Z",
"WallOutlet":"M3,3 H17 V17 H3 Z M4.5,4.5 H15.5 V15.5 H4.5 Z M6.5,6.5 H13.5 V13.5 H6.5 Z M8,8 H12 V12 H8 Z M8.5,9 H9.5 V11.5 H8.5 Z M10.5,9 H11.5 V11.5 H10.5 Z",
"Pc":"M2,3 H18 V14 H2 Z M3.5,4.5 H16.5 V12.5 H3.5 Z M9,14 H11 V16.5 H9 Z M6,16.5 H14 V18 H6 Z",
"AccessPoint":"M3,10 A7,7 0 1 1 17,10 A7,7 0 1 1 3,10 Z M4.5,10 A5.5,5.5 0 1 1 15.5,10 A5.5,5.5 0 1 1 4.5,10 Z M8.5,10 A1.5,1.5 0 1 1 11.5,10 A1.5,1.5 0 1 1 8.5,10 Z M6,10 A4,4 0 0 1 14,10 H12.5 A2.5,2.5 0 0 0 7.5,10 Z",
"IpCamera":"M2,6.5 H14 V13.5 H2 Z M3.5,8 H12.5 V12 H3.5 Z M6.5,10 A1.5,1.5 0 1 1 9.5,10 A1.5,1.5 0 1 1 6.5,10 Z M14,8 L18,6 V14 L14,12 Z M8,13.5 H10 V16 H8 Z M6.5,16 H11.5 V17.5 H6.5 Z",
"Printer":"M5.5,3 H14.5 V8 H5.5 Z M7,4.5 H13 V6.5 H7 Z M2,8 H18 V15 H2 Z M3.5,9.5 H16.5 V13.5 H3.5 Z M6,11.5 H14 V12.5 H6 Z",
"Poe":"M11.5,1 L4,11 H9 L7.5,19 L16,8.5 H11 L13.5,1 Z",
"Warning":"M10,1.5 L19,18.5 H1 Z M10,5 L16.5,17 H3.5 Z M9,8 H11 V13.5 H9 Z M9,14.5 H11 V16.5 H9 Z",
"Devices":"M1,2 H13 V11 H1 Z M2.5,3.5 H11.5 V9.5 H2.5 Z M6,11 H8 V13 H6 Z M4,13 H10 V14.5 H4 Z M14,7 H19 V18 H14 Z M15.5,8.5 H17.5 V16.5 H15.5 Z",
}
_n=[100]
def nid():
    _n[0]+=1; return f"1:{_n[0]}"
def col(h):
    h=h.lstrip('#'); a=int(h[6:8],16)/255 if len(h)==8 else 1
    return {"r":int(h[0:2],16)/255,"g":int(h[2:4],16)/255,"b":int(h[4:6],16)/255,"a":a}
def paint(h,op=None):
    p={"type":"SOLID","color":col(h)}
    if op is not None: p["opacity"]=op
    return p
def bb(x,y,w,h): return {"x":x,"y":y,"width":w,"height":h}
def node(typ,name,x,y,w,h,fill=None,stroke=None,sw=1,r=0,children=None,dash=None,effects=None,link=None,op=None,fop=None,clip=True,id=None,salign="INSIDE"):
    n={"id":id or nid(),"type":typ,"name":name,"absoluteBoundingBox":bb(x,y,w,h)}
    n["fills"]=[paint(fill,fop)] if fill else []
    if stroke: n["strokes"]=[paint(stroke)]; n["strokeWeight"]=sw; n["strokeAlign"]=salign
    if r: n["cornerRadius"]=r
    if dash: n["strokeDashes"]=dash
    if effects: n["effects"]=effects
    if link: n["transitionNodeID"]=link; n["transitionDuration"]=200; n["transitionEasing"]="EASE_OUT"
    if op is not None: n["opacity"]=op
    if typ in("FRAME","COMPONENT","SECTION"): n["children"]=children if children is not None else []; 
    if typ in ("FRAME","COMPONENT"): n["clipsContent"]=clip
    return n
def frame(name,x,y,w,h,**k): return node("FRAME",name,x,y,w,h,**k)
def rect(name,x,y,w,h,**k): return node("RECTANGLE",name,x,y,w,h,**k)
def ellipse(name,x,y,w,h,**k): return node("ELLIPSE",name,x,y,w,h,**k)
def shadow(c,y=8,r=16): return [{"type":"DROP_SHADOW","visible":True,"color":col(c),"offset":{"x":0,"y":y},"radius":r,"blendMode":"NORMAL"}]
def twidth(s,size,family=SEG,weight=400):
    if family==MONO: return len(s)*size*0.55
    if family==ICO: return size
    f=0.56 if weight>=600 else 0.53
    return sum((0.45 if ch in "il.,:;·|'!" else 0.5 if ch==" " else 0.7 if ch=="-" else 1.5 if ch in "MWm@" else 1.12 if ch.isupper() else 1.0) for ch in s)*size*f
def text(s,x,y,size=13,color="#FFFFFF",weight=400,family=SEG,w=None,align="LEFT",name=None,lh=None,op=None):
    tw=w if w else twidth(s,size,family,weight)+2
    if family==MONO: y+=round(size*0.15,1)
    h=round((lh or size*1.33)*(s.count("\n")+1))
    n={"id":nid(),"type":"TEXT","name":name or s[:40],"characters":s,"absoluteBoundingBox":bb(x,y,tw,h),
       "style":{"fontFamily":family,"fontWeight":weight,"fontSize":size,"textAlignHorizontal":align,"textAutoResize":"HEIGHT" if w else "WIDTH_AND_HEIGHT","lineHeightPx":lh or size*1.33},
       "fills":[paint(color)]}
    if op is not None: n["opacity"]=op
    return n
def scale_path(p,s):
    toks=re.findall(r"[A-Za-z]|-?\d*\.?\d+",p); out=[]; cmd=None; argi=0
    for t in toks:
        if t.isalpha(): cmd=t; argi=0; out.append(t); continue
        v=float(t)
        if cmd=="A":
            if argi%7 in (2,3,4): out.append(t)
            else: out.append(f"{v*s:.3f}")
        else: out.append(f"{v*s:.3f}")
        argi+=1
    return " ".join(out)
def icon(key,x,y,size,color,name=None):
    s=size/20
    return {"id":nid(),"type":"VECTOR","name":name or f"Icon/{key}","absoluteBoundingBox":bb(x,y,size,size),"size":{"x":size,"y":size},
            "fills":[paint(color)],"fillGeometry":[{"path":scale_path(ICONS[key],s),"windingRule":"EVENODD"}]}
def tri(x,y,dirn,color,s=10):
    paths={"r":f"M0 0 L{s} {s/2} L0 {s} Z","l":f"M{s} 0 L0 {s/2} L{s} {s} Z","d":f"M0 0 L{s} 0 L{s/2} {s} Z","u":f"M0 {s} L{s} {s} L{s/2} 0 Z"}
    return {"id":nid(),"type":"VECTOR","name":"Arrowhead","absoluteBoundingBox":bb(x,y,s,s),"size":{"x":s,"y":s},"fills":[paint(color)],"fillGeometry":[{"path":paths[dirn],"windingRule":"NONZERO"}]}
def glyph(ch,x,y,size,color,name="Glyph"):
    return text(ch,x,y,size,color,family=ICO,name=name,w=size+2,align="CENTER",lh=size)
def connector(pts,color,label=None,lpos=None,lcolor=None,bg=None,both=False,th=2,name="Flujo",fs=13,s=11):
    """Ortogonal: pts=[(x,y),...]. Flecha en el último punto."""
    out=[]
    for i,(a,b) in enumerate(zip(pts,pts[1:])):
        (x1,y1),(x2,y2)=a,b
        last=i==len(pts)-2; first=i==0
        if y1==y2:
            d=1 if x2>x1 else -1
            if last: x2-=d*s
            if first and both: x1+=d*s
            out.append(rect("seg",min(x1,x2),y1-th/2,abs(x2-x1),th,fill=color))
        else:
            d=1 if y2>y1 else -1
            if last: y2-=d*s
            if first and both: y1+=d*s
            out.append(rect("seg",x1-th/2,min(y1,y2),th,abs(y2-y1),fill=color))
    def head(p,q):
        (x1,y1),(x2,y2)=p,q
        if y1==y2: return tri(x2-s if x2>x1 else x2,y2-s/2,"r" if x2>x1 else "l",color,s)
        return tri(x2-s/2,y2-s if y2>y1 else y2,"d" if y2>y1 else "u",color,s)
    out.append(head(pts[-2],pts[-1]))
    if both: out.append(head(pts[1],pts[0]))
    if label:
        lx,ly=lpos; tw=twidth(label,fs,SEG,600)+fs*1.6
        out.append(rect("label-bg",lx,ly,tw,fs*2,fill=bg or "#FFFFFF",stroke=color,sw=max(1,th/2),r=fs))
        out.append(text(label,lx+fs*0.8,ly+fs*0.38,fs,lcolor or color,600,name="Etiqueta flujo: "+label))
    return [group(name,out)]
def group(name,kids):
    xs=[k["absoluteBoundingBox"] for k in kids]
    x0=min(b["x"] for b in xs);y0=min(b["y"] for b in xs);x1=max(b["x"]+b["width"] for b in xs);y1=max(b["y"]+b["height"] for b in xs)
    return {"id":nid(),"type":"GROUP","name":name,"absoluteBoundingBox":bb(x0,y0,x1-x0,y1-y0),"fills":[],"children":kids}
