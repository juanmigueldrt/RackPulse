# Componentes compartidos para los módulos ampliados (tablas, formularios, modales, plano, mapa)
from ui import *
from reg import SID, nav_links, ACTIVE, other
G=dict(add="",edit="",dele="",search="",filter="",export="",imp="",more="",chev="",chevd="",
       close="",check="",info="",topo="",openw="",zin="",zout="",fit="",undo="",redo="",flip="",
       loc="",cal="",cols="",sort="",save="",lock="",people="",globe="",wifi="",eth="",cam="",
       phone="",printer="",desk="",laptop="",pic="",warn="",star="",mail="",link="",map="",home="",
       folder="",card="",shield="",clock="",text="",emoji="",copy="",up="",down="")
ICONS["Pin"]="M10,0 C5,0 1.5,3.6 1.5,8 C1.5,13.5 10,20 10,20 C10,20 18.5,13.5 18.5,8 C18.5,3.6 15,0 10,0 Z M10,4.5 A3.5,3.5 0 1 1 10,11.5 A3.5,3.5 0 1 1 10,4.5 Z"
ICONS["RectTool"]="M2,4 H18 V16 H2 Z M3.5,5.5 H16.5 V14.5 H3.5 Z"
ICONS["PolyTool"]="M3,6 L9,2 L17,5 L16,15 L6,17 Z M4.7,6.7 L6.9,15.3 L14.6,13.8 L15.4,6 L9.2,3.7 Z"
ICONS["Compass"]="M10,1 L14,10 L10,19 L6,10 Z M10,4.5 L7.6,10 H12.4 Z"
DEVGLYPH={"AccessPoint":"AccessPoint","IpCamera":"IpCamera","Pc":"Pc","Printer":"Printer","Rack":"Rack","Switch":"Switch","WallOutlet":"WallOutlet",
          "Isp":G["globe"],"Laptop":G["laptop"],"Phone":G["phone"],"Router":"Router","PatchPanel":"PatchPanel"}
def devicon(kind,x,y,s,c):
    ic=DEVGLYPH.get(kind,kind)
    return icon(ic,x,y,s,c) if ic in ICONS else glyph(ic,x,y+1,s-2,c,"Glyph "+kind)

def line(pts,color,w=2,dash=None,name="Línea",op=None):
    import math
    segs=[]
    for p,q in zip(pts,pts[1:]):
        L=math.hypot(q[0]-p[0],q[1]-p[1])
        if L<0.01: continue
        if not dash: segs.append((p,q)); continue
        on,off=dash[0],dash[1]; d=0
        while d<L:
            e=min(d+on,L); f0,f1=d/L,e/L
            segs.append(((p[0]+(q[0]-p[0])*f0,p[1]+(q[1]-p[1])*f0),(p[0]+(q[0]-p[0])*f1,p[1]+(q[1]-p[1])*f1))); d=e+off
    polys=[]
    for p,q in segs:
        L=math.hypot(q[0]-p[0],q[1]-p[1]); ux,uy=(q[0]-p[0])/L,(q[1]-p[1])/L; nx,ny=-uy*w/2,ux*w/2
        p0=(p[0]-ux*w/4,p[1]-uy*w/4); q0=(q[0]+ux*w/4,q[1]+uy*w/4)
        polys.append([(p0[0]+nx,p0[1]+ny),(q0[0]+nx,q0[1]+ny),(q0[0]-nx,q0[1]-ny),(p0[0]-nx,p0[1]-ny)])
    xs=[v[0] for pl in polys for v in pl]; ys=[v[1] for pl in polys for v in pl]
    x0,y0=min(xs),min(ys); ww=max(max(xs)-x0,0.5); hh=max(max(ys)-y0,0.5)
    d=" ".join("M"+" L".join(f"{v[0]-x0:.2f} {v[1]-y0:.2f}" for v in pl)+" Z" for pl in polys)
    n={"id":nid(),"type":"VECTOR","name":name,"absoluteBoundingBox":bb(x0,y0,ww,hh),"size":{"x":ww,"y":hh},
       "fills":[paint(color)],"fillGeometry":[{"path":d,"windingRule":"NONZERO"}]}
    if op is not None: n["opacity"]=op
    return n

def crumbs(th,x,y,parts,links=None):
    t=T[th]; k=[]; links=links or {}
    for i,p in enumerate(parts):
        last=i==len(parts)-1; w=twidth(p,12,SEG,600 if not last else 400)+2
        if not last and links.get(p):
            f=frame(f"Breadcrumb/{p}",x,y,w,18,link=links[p]); f["children"].append(text(p,x,y,12,t["accent"],600)); k.append(f)
        else: k.append(text(p,x,y,12,t["text2"] if not last else t["text"]))
        x+=w+4
        if not last: k.append(glyph(G["chev"],x,y+3,9,t["text2"],"Chevron")); x+=16
    return k

def page_head(th,x,y,parts,title,count=None,links=None):
    t=T[th]; k=crumbs(th,x,y,parts,links)
    k.append(text(title,x,y+24,22,t["text"],600,name="Header/Title"))
    if count: k.append(text(count,x+twidth(title,22,SEG,600)+14,y+33,13,t["text2"],name="Header/Count"))
    return k

def iconbtn(th,x,y,g,link=None,active=False,s=32,name=None,tip=None):
    t=T[th]; f=frame(name or f"IconButton/{tip or 'acción'}",x,y,s,s,fill=t["accent"] if active else None,fop=0.16 if active else None,r=6,link=link,stroke=None)
    ch=devicon(g,x+(s-16)/2,y+(s-16)/2,16,t["accent"] if active else t["text"]) if (g in ICONS) else glyph(g,x+(s-14)/2,y+(s-14)/2,14,t["accent"] if active else t["text"],"Glyph")
    f["children"].append(ch); return f

def tabs(th,x,y,items,active,links=None,fs=14):
    t=T[th]; k=[]; links=links or {}
    for it in items:
        sel=it==active; w=twidth(it,fs,SEG,600)+24
        f=frame(f"Tab/{it}"+(" (seleccionada)" if sel else ""),x,y,w,36,link=links.get(it))
        f["children"].append(text(it,x+12,y+8,fs,t["text"] if sel else t["text2"],600 if sel else 400))
        if sel: f["children"].append(rect("Tab indicator",x+12,y+33,w-24,3,fill=t["accent"],r=1.5))
        k.append(f); x+=w+4
    return k

def seg(th,x,y,items,active,links=None,h=30,name="SegmentedControl"):
    t=T[th]; links=links or {}; k=[]; ws=[twidth(i,12,SEG,600)+24 for i in items]; W_=sum(ws)+4
    k.append(rect(name,x,y,W_,h,fill=t["hover"],stroke=t["border"],r=6)); xx=x+2
    for it,w in zip(items,ws):
        sel=it==active
        f=frame(f"{name}/{it}"+(" (seleccionado)" if sel else ""),xx,y+2,w,h-4,fill=t["surface"] if sel else None,stroke=t["border"] if sel else None,r=4,link=links.get(it))
        f["children"].append(text(it,xx+12,y+h/2-8,12,t["text"] if sel else t["text2"],600 if sel else 400)); k.append(f); xx+=w
    return k,W_

def chip(th,x,y,label,on=False,c=None,h=26,glyph_ch=None):
    t=T[th]; col_=c or t["accent"]; w=twidth(label,12,SEG,600)+(40 if (on or glyph_ch) else 22)
    f=frame(f"Chip/{label}"+(" (activo)" if on else ""),x,y,w,h,fill=col_ if on else None,fop=0.16 if on else None,stroke=col_ if on else t["border"],r=h/2)
    tx=x+11
    if on: f["children"].append(glyph(G["check"],x+10,y+h/2-6,11,col_,"Glyph check")); tx=x+27
    elif glyph_ch: f["children"].append(glyph(glyph_ch,x+10,y+h/2-6,11,t["text2"],"Glyph")); tx=x+27
    f["children"].append(text(label,tx,y+h/2-8,12,col_ if on else t["text"],600 if on else 400)); return f,w

def badge(th,x,y,label,c,solid=False,size=11):
    t=T[th]; w=twidth(label,size,SEG,700)+14
    return [rect("Badge "+label,x,y,w,20,fill=c,fop=None if solid else 0.16,stroke=None if solid else c,r=4),text(label,x+7,y+3,size,t["on"] if solid else c,700)],w

def field(th,x,y,w,label,value="",req=False,ph=None,kind=None,h=None,mono=False,focus=False):
    t=T[th]; h=h or (76 if kind=="multi" else 32); k=[]
    k.append(text(label+(" *" if req else ""),x,y,12,t["text"],600))
    b=frame(f"TextBox/{label}",x,y+20,w,h,fill=t["surface"],stroke=t["accent"] if focus else t["border"],r=4)
    v=value or ph or ""; vc=t["text"] if value else t["text2"]
    if kind=="multi": b["children"].append(text(v,x+10,y+28,12,vc,w=w-20,lh=18))
    else: b["children"].append(text(v,x+10,y+20+h/2-9,13 if not mono else 12,vc,family=MONO if mono else SEG))
    if kind=="combo": b["children"].append(glyph(G["chevd"],x+w-24,y+20+h/2-5,10,t["text2"],"Glyph chevron"))
    if kind=="date": b["children"].append(glyph(G["cal"],x+w-26,y+20+h/2-7,13,t["text2"],"Glyph calendario"))
    b["children"].append(rect("Underline",x+1,y+19+h,w-2,2 if focus else 1,fill=t["accent"] if focus else t["text2"],fop=None if focus else 0.5))
    k.append(b); return k,20+h+14

def card2(th,name,x,y,w,h,title=None,fill=None,**kw):
    t=T[th]; c=frame(name,x,y,w,h,fill=fill or t["surface"],stroke=t["border"],r=8,**kw)
    if title: c["children"].append(text(title,x+16,y+14,14,t["text"],600))
    return c

def section_label(th,x,y,s,w=None,collapse=True):
    t=T[th]; k=[text(s,x,y,11,t["text2"],700)]
    if collapse and w: k.append(glyph("",x+w-14,y+2,10,t["text2"],"Glyph colapsar"))
    return k

def slider(th,x,y,w,label,val):
    t=T[th]; k=[text(label,x,y,12,t["text"],600),text(f"{val} %",x+w-40,y,12,t["text2"],w=40,align="RIGHT",family=MONO)]
    k.append(rect("Slider/Track",x,y+28,w,4,fill=t["border"],r=2)); k.append(rect("Slider/Fill",x,y+28,w*val/100,4,fill=t["accent"],r=2))
    k.append(ellipse("Slider/Thumb",x+w*val/100-9,y+21,18,18,fill=t["elev"],stroke=t["border"])); k.append(ellipse("Thumb dot",x+w*val/100-5,y+25,10,10,fill=t["accent"]))
    return k

def checkbox(th,x,y,label,on=False,size=13):
    t=T[th]; k=[rect("CheckBox"+(" (marcado)" if on else ""),x,y,18,18,fill=t["accent"] if on else None,stroke=None if on else t["text2"],r=4)]
    if on: k.append(glyph(G["check"],x+3,y+3,12,t["on"],"Glyph check"))
    if label: k.append(text(label,x+28,y,size,t["text"]))
    return k

def radio(th,x,y,label,on=False):
    t=T[th]; k=[ellipse("RadioButton",x,y,18,18,stroke=t["accent"] if on else t["text2"],sw=1.5)]
    if on: k.append(ellipse("Radio dot",x+5,y+5,8,8,fill=t["accent"]))
    k.append(text(label,x+28,y,13,t["text"])); return k

# ---------------- Tabla ----------------
def table(th,x,y,w,cols,rows,sel=None,hov=None,rh=40,name="DataGrid",pager=None,fs=13,rowlinks=None,checkcol=False):
    t=T[th]; n=len(rows); H=38+n*rh+(46 if pager else 0); rowlinks=rowlinks or {}
    c=frame(name,x,y,w,H,fill=t["surface"],stroke=t["border"],r=8); k=c["children"]
    k.append(rect("Header row",x+1,y+1,w-2,37,fill=t["hover"],fop=0.6,r=8))
    xs=[]; cx=x+16+(28 if checkcol else 0)
    for lab,cw in cols: xs.append(cx); cx+=cw
    if checkcol: k+=checkbox(th,x+16,y+10,None)
    for (lab,cw),cx in zip(cols,xs):
        k.append(text(lab,cx,y+11,12,t["text2"],600))
        if lab and lab!="Acciones": k.append(glyph(G["sort"],cx+twidth(lab,12,SEG,600)+5,y+14,9,t["text2"],"Glyph ordenar"))
    k.append(rect("Header divider",x+1,y+37,w-2,1,fill=t["border"]))
    for i,row in enumerate(rows):
        ry=y+38+i*rh; issel=i==sel
        rf=frame(f"DataGridRow {i+1}"+(" (seleccionada)" if issel else " (PointerOver)" if i==hov else ""),x+1,ry,w-2,rh,fill=t["accent"] if issel else (t["hover"] if i==hov else None),fop=0.14 if issel else None,link=rowlinks.get(i))
        rk=rf["children"]
        if issel: rk.append(rect("SelectionIndicator",x+4,ry+rh/2-8,3,16,fill=t["accent"],r=1.5))
        if checkcol: rk+=checkbox(th,x+16,ry+rh/2-9,None,on=issel)
        for cell,cx,(lab,cw) in zip(row,xs,cols):
            if cell is None: continue
            if isinstance(cell,str): cell=dict(t=cell)
            kd=cell.get("k"); ty=ry+rh/2-9
            if kd=="mono": rk.append(text(cell["t"],cx,ty+1,fs-1,t["text"],cell.get("w",400),MONO))
            elif kd=="b": rk.append(text(cell["t"],cx,ty,fs,t["text"],600))
            elif kd=="sub":
                rk.append(text(cell["t"],cx,ry+rh/2-17,fs,t["text"],600)); rk.append(text(cell["s"],cx,ry+rh/2+1,11,t["text2"]))
            elif kd=="link":
                f=frame("Enlace/"+cell["t"],cx,ty,twidth(cell["t"],fs,MONO if cell.get("mono") else SEG,600)+4,20,link=cell.get("link"))
                f["children"]+=[text(cell["t"],cx,ty,fs if not cell.get("mono") else fs-1,t["accent"],600,MONO if cell.get("mono") else SEG),rect("Subrayado",cx,ty+17,twidth(cell["t"],fs,MONO if cell.get("mono") else SEG,600),1,fill=t["accent"],fop=0.6)]
                rk.append(f)
            elif kd=="pill":
                pl,_=pill(cell["t"],cx,ry+rh/2-10,t[cell.get("c","text2")] if cell.get("c","text2") in t else cell["c"],th,0.16,11); rk+=pl
            elif kd=="pills":
                px=cx
                for lab_,cc in cell["items"]:
                    pl,pw=pill(lab_,px,ry+rh/2-10,t[cc] if cc in t else cc,th,0.16,11); rk+=pl; px+=pw+6
            elif kd=="badges":
                px=cx
                for lab_,cc,solid in cell["items"]:
                    bl,bw=badge(th,px,ry+rh/2-10,lab_,t[cc] if cc in t else cc,solid,10); rk+=bl; px+=bw+5
            elif kd=="dot":
                rk.append(ellipse("Color",cx,ry+rh/2-5,10,10,fill=cell["c"])); rk.append(text(cell["t"],cx+18,ty,fs,t["text"],600))
            elif kd=="icon":
                rk.append(devicon(cell["i"],cx,ry+rh/2-8,16,t["text2"])); rk.append(text(cell["t"],cx+24,ty,fs,t["text"],cell.get("w",400),MONO if cell.get("mono") else SEG))
            elif kd=="bar":
                p=cell["v"]; bw=cw-56; colr=t["up"] if p>=70 else t["poe"] if p>=40 else t["down"]
                rk.append(rect("Barra/Track",cx,ry+rh/2-2,bw,5,fill=t["border"],r=2.5)); rk.append(rect("Barra/Fill",cx,ry+rh/2-2,bw*p/100,5,fill=colr,r=2.5))
                rk.append(text(f"{p}%",cx+bw+6,ry+rh/2-8,11,t["text2"],family=MONO))
            elif kd=="act":
                ax=cx
                for g_,lk,tip in cell["items"]:
                    rk.append(iconbtn(th,ax,ry+rh/2-14,g_,link=lk,s=28,tip=tip)); ax+=30
            else: rk.append(text(cell["t"],cx,ty,fs,t[cell.get("c","text")] if cell.get("c","text") in t else cell["c"],cell.get("w",400)))
        rk.append(rect("Row divider",x+12,ry+rh-1,w-24,1,fill=t["border"],fop=0.6))
        k.append(rf)
    if pager:
        py=y+H-46
        k.append(text(pager,x+16,py+15,12,t["text2"]))
        k.append(text("Filas por página",x+w-330,py+15,12,t["text2"]))
        cb=frame("ComboBox/Filas",x+w-226,py+8,64,28,stroke=t["border"],r=4); cb["children"]+=[text("25",x+w-216,py+13,12,t["text"]),glyph(G["chevd"],x+w-184,py+17,9,t["text2"],"Chevron")]; k.append(cb)
        for j,g_ in enumerate(["","1",""]):
            bx=x+w-140+j*36
            f=frame("Pager/"+("Anterior" if j==0 else "Página 1" if j==1 else "Siguiente"),bx,py+8,30,28,fill=t["accent"] if j==1 else None,fop=0.16 if j==1 else None,r=4)
            f["children"].append(glyph(g_,bx+9,py+15,11,t["text2"]) if j!=1 else text("1",bx,py+13,12,t["accent"],700,w=30,align="CENTER")); k.append(f)
    return c

def modal(th,X,Y,H,w,h,title,sub=None,close_link=None):
    t=T[th]; dx=X+(W-w)/2; dy=Y+max(40,(H-h)/2)
    scrim=rect("Smoke (capa modal)",X,Y,W,H,fill="#000000",fop=0.5 if th=="dark" else 0.32)
    d=frame("ContentDialog · "+title,dx,dy,w,h,fill=t["elev"],stroke=t["border"],r=8,effects=shadow("#00000066",16,48))
    d["children"].append(text(title,dx+24,dy+22,20,t["text"],600))
    if sub: d["children"].append(text(sub,dx+24,dy+52,12,t["text2"],w=w-80))
    d["children"].append(iconbtn(th,dx+w-48,dy+16,G["close"],link=close_link,tip="Cerrar"))
    d["children"].append(rect("Footer",dx+1,dy+h-72,w-2,71,fill=t["canvas"],r=8))
    return [scrim,d],d

# ---------------- Plano de planta ----------------
ROOMS=[("CPD · MDF",0.02,0.05,0.17,0.29),("Recepción",0.19,0.05,0.28,0.29),("Sala Reuniones",0.47,0.05,0.24,0.29),("Dirección",0.71,0.05,0.27,0.29),
       ("Pasillo",0.02,0.34,0.96,0.12),("Open Space",0.02,0.46,0.48,0.49),("Almacén",0.50,0.46,0.22,0.49),("Aseos",0.72,0.46,0.26,0.2),("Entrada",0.72,0.66,0.26,0.29)]
PDEVS=[("RACK-CPD-01","Rack",0.105,0.19),("ISP-01","Isp",0.045,0.09),("AP01","AccessPoint",0.33,0.21),("AP02","AccessPoint",0.6,0.40),("AP03","AccessPoint",0.25,0.71),
       ("CAM01","IpCamera",0.88,0.86),("CAM02","IpCamera",0.62,0.58),("A/01","WallOutlet",0.40,0.10),("A/02","WallOutlet",0.12,0.58),("A/03","WallOutlet",0.84,0.12),
       ("PC-REC-001","Pc",0.29,0.29),("PRN-P0-01","Printer",0.64,0.86),("TEL-DIR-01","Phone",0.80,0.22),("LAP-OS-07","Laptop",0.38,0.80)]
PLINKS=[("RACK-CPD-01",d) for d in ["ISP-01","AP01","AP02","AP03","CAM01","CAM02","A/01","A/02","A/03","PRN-P0-01","TEL-DIR-01"]]

# ---------------- Cables UTP: trazado ortogonal (líneas rectas + codos 90° en "L") ----------------
UV={d:(u,v) for d,_,u,v in PDEVS}
KIND={d:kd for d,kd,_,_ in PDEVS}
LANE_ORDER=[b for _,b in PLINKS]+["PC-REC-001","LAP-OS-07"]
def cable_color(th,a,b):
    t=T[th]; kd=KIND.get(b if a=="RACK-CPD-01" else a)
    if "ISP-01" in (a,b): return t["poe"]
    return {"AccessPoint":VLANC[th]["wifi"],"IpCamera":VLANC[th]["cctv"],"Printer":t["up"]}.get(kd,t["accent"])
VLANC={"dark":{"wifi":"#22B8CF","cctv":"#B07CFF"},"light":{"wifi":"#0B8FA3","cctv":"#7C4DDB"}}
def bundle_routes(links,pos,M,w):
    """Haz de cables desde el rack: carriles paralelos con paso w+1 (1 px libre entre bordes), curvas
    anidadas sin solapamiento; cada cable sólo usa tramos H/V con codos de 90° en "L"."""
    pitch=w+1; rx,ry=pos["RACK-CPD-01"]; ycor=M(0,0.40)[1]
    rack=[b for a,b in links if a=="RACK-CPD-01" and b!="ISP-01"]
    up=sorted([b for b in rack if UV[b][1]<0.34],key=lambda d:UV[d][0])        # suben: carril superior sale primero
    dn=sorted([b for b in rack if UV[b][1]>=0.34],key=lambda d:-UV[d][0])      # bajan: carril inferior sale primero
    lanes=up+dn; n=len(lanes)
    ly={d:ycor-(n-1)*pitch/2+i*pitch for i,d in enumerate(lanes)}
    vx={d:rx+(n-1)*pitch/2-i*pitch for i,d in enumerate(lanes)}             # carril superior = bajada más a la derecha (curva interior)
    out=[]
    for a,b in links:
        (x1,y1),(x2,y2)=pos[a],pos[b]
        if a=="RACK-CPD-01" and b in ly: pts=[(vx[b],y1),(vx[b],ly[b]),(x2,ly[b]),(x2,y2)]
        else: pts=[(x1,y1),(x2,y1),(x2,y2)]                                  # "L" H→V
        out.append((a,b,pts))
    return out
def ortho(pts,color,w=2,name="Cable UTP",op=None,dash=None):
    pts=[p for i,p in enumerate(pts) if i==0 or abs(p[0]-pts[i-1][0])>0.01 or abs(p[1]-pts[i-1][1])>0.01]
    """Polilínea ortogonal con rectángulos (esquinas a 90° rellenas)."""
    out=[]
    for (x1,y1),(x2,y2) in zip(pts,pts[1:]):
        if abs(x1-x2)<0.01 and abs(y1-y2)<0.01: continue
        assert abs(x1-x2)<0.01 or abs(y1-y2)<0.01, "tramo diagonal"
        hz=abs(y1-y2)<0.01
        a0,a1=(min(x1,x2),max(x1,x2)) if hz else (min(y1,y2),max(y1,y2))
        a0-=w/2; a1+=w/2   # extremos cuadrados: codo de 90° relleno
        spans=[(a0,a1)]
        if dash:
            spans=[]; d=a0
            while d<a1: spans.append((d,min(d+dash[0],a1))); d+=dash[0]+dash[1]
        for s0,s1 in spans:
            out.append(rect("tramo",s0,y1-w/2,s1-s0,w,fill=color,op=op) if hz else rect("tramo",x1-w/2,s0,w,s1-s0,fill=color,op=op))
    return [group(name,out)] if out else []
def floorplan(th,x,y,w,h,vp=(0,0,1,1),sel=None,links=None,traces=True,focus=None,wireless=None,name="Plano arquitectónico"):
    t=T[th]; links=links or {}
    f=frame(name,x,y,w,h,fill=t["hover"] if th=="light" else "#171A20",clip=True); k=f["children"]
    M=lambda u,v:(x+(u-vp[0])/vp[2]*w, y+(v-vp[1])/vp[3]*h); z=min(1/vp[2],2.2)
    # rejilla
    step=40*z
    gx=x
    while gx<x+w: k.append(rect("Rejilla",gx,y,1,h,fill=t["border"],fop=0.35)); gx+=step
    gy=y
    while gy<y+h: k.append(rect("Rejilla",x,gy,w,1,fill=t["border"],fop=0.35)); gy+=step
    for nm,u,v,rw,rh in ROOMS:
        a=M(u,v); b=M(u+rw,v+rh); hl=focus==nm
        k.append(rect(f"Habitación · {nm}",a[0],a[1],b[0]-a[0],b[1]-a[1],fill=t["accent"] if hl else t["surface"],fop=0.10 if hl else 0.9,stroke=t["accent"] if hl else t["text2"],sw=3 if hl else 2))
        k.append(text(nm.upper(),a[0]+8*z,a[1]+6*z,10*min(z,1.4),t["accent"] if hl else t["text2"],700))
    pos={d:M(u,v) for d,_,u,v in PDEVS}
    if wireless:
        for d,r_ in wireless:
            cx,cy=pos[d]; R=r_*z
            k.append(ellipse("Cobertura Wi-Fi "+d,cx-R,cy-R,2*R,2*R,fill=t["accent"],fop=0.06,stroke=t["accent"],sw=1.5,dash=[6,5]))
    if traces:
        lw_=2 if z<1.5 else 2.5
        for a,b,pts in bundle_routes(traces if isinstance(traces,list) else PLINKS,pos,M,lw_):
            k+=ortho(pts,cable_color(th,a,b),lw_,name=f"Cable UTP ortogonal (90° L) · {a} → {b}")
    s=min(30*z,46)
    for d,kind,u,v in PDEVS:
        cx,cy=pos[d]
        if cx<x-40 or cx>x+w+40 or cy<y-40 or cy>y+h+40: continue
        issel=d==sel; israck=kind=="Rack"
        g=frame(f"Dispositivo en plano · {d}"+(" (seleccionado)" if issel else ""),cx-s/2,cy-s/2,s,s,fill=t["accent"] if (israck or issel) else t["elev"],stroke=t["accent"] if issel else t["text2"],sw=3 if issel else 1.5,r=s/2 if not israck else 6,link=links.get(d))
        g["children"].append(devicon(kind,cx-s*0.3,cy-s*0.3,s*0.6,t["on"] if (israck or issel) else t["text"]))
        k.append(g)
        if issel: k.append(ellipse("Halo selección",cx-s/2-6,cy-s/2-6,s+12,s+12,stroke=t["accent"],sw=2,dash=[4,3]))
        lab=d; lw=twidth(lab,10,MONO)+10
        k.append(rect("Etiqueta",cx-lw/2,cy+s/2+4,lw,16,fill=t["canvas"],fop=0.85,r=3)); k.append(text(lab,cx-lw/2+5,cy+s/2+5,10,t["text"],700,MONO))
    return f,pos

# ---------------- Mapa (OpenStreetMap / MapLibre) ----------------
def osm_map(th,x,y,w,h,pins,links=None,name="MapLibre GL · teselas OpenStreetMap"):
    t=T[th]; links=links or {}
    C=dict(land="#1B1F26",park="#1E3527",water="#173149",road="#2B313B",major="#3E4552",lab="#8A93A0") if th=="dark" else dict(land="#F2EFE9",park="#CDEBB0",water="#AAD3DF",road="#FFFFFF",major="#F9D59A",lab="#6B7280")
    f=frame(name,x,y,w,h,fill=C["land"],r=8,stroke=t["border"],clip=True); k=f["children"]
    k.append(rect("Parque del Retiro",x+w*0.58,y+h*0.42,w*0.18,h*0.36,fill=C["park"],r=18))
    k.append(rect("Casa de Campo",x-20,y+h*0.05,w*0.16,h*0.5,fill=C["park"],r=30))
    k.append(line([(x-10,y+h*0.95),(x+w*0.2,y+h*0.8),(x+w*0.35,y+h*0.9),(x+w*0.5,y+h+20)],C["water"],14,name="Río Manzanares"))
    for i in range(1,9): k.append(rect("Calle",x,y+i*h/9,w,3,fill=C["road"]))
    for i in range(1,14): k.append(rect("Calle",x+i*w/14,y,3,h,fill=C["road"]))
    k.append(rect("Calle de Alcalá",x,y+h*0.36,w,8,fill=C["major"])); k.append(rect("Paseo de la Castellana",x+w*0.52,y,8,h,fill=C["major"]))
    k.append(line([(x+w*0.1,y+h),(x+w*0.45,y+h*0.2),(x+w*0.7,y-10)],C["major"],7,name="Gran Vía"))
    k.append(line([(x+w*0.82,y),(x+w*0.96,y+h*0.55),(x+w*0.88,y+h)],C["major"],9,name="M-30"))
    for s_,lx,ly in [("Calle de Alcalá",0.62,0.32),("Paseo de la Castellana",0.535,0.08),("Gran Vía",0.30,0.47),("M-30",0.93,0.30),("Parque del Retiro",0.61,0.56),("Casa de Campo",0.01,0.12),("CHAMBERÍ",0.30,0.12),("SALAMANCA",0.70,0.17),("RETIRO",0.73,0.82)]:
        k.append(text(s_,x+w*lx,y+h*ly,11 if s_.isupper() else 10,C["lab"],700 if s_.isupper() else 400))
    # pines
    for nm,u,v,active,cnt in pins:
        px,py=x+w*u,y+h*v; s=40 if active else 32
        g=frame(f"Pin · {nm}"+(" (activo)" if active else ""),px-s/2,py-s,s,s,link=links.get(nm))
        g["children"].append(icon("Pin",px-s/2,py-s,s,t["accent"] if active else (t["poe"] if cnt==0 else t["up"])))
        k.append(g)
        if active: k.append(ellipse("Pulso",px-14,py-6,28,12,fill=t["accent"],fop=0.25))
    # controles
    cx_=x+w-52
    ctl=frame("Controles de mapa (zoom / brújula / centrar)",cx_,y+16,36,148,fill=t["elev"],stroke=t["border"],r=6,effects=shadow(t["shadow"],2,8))
    for j,(g_,nm) in enumerate([(G["add"],"Acercar"),("","Alejar"),("Compass","Brújula"),(G["loc"],"Centrar")]):
        yy=y+16+j*37
        if j: ctl["children"].append(rect("Divider",cx_+6,yy,24,1,fill=t["border"]))
        ctl["children"].append(icon(g_,cx_+9,yy+10,18,t["down"]) if g_=="Compass" else glyph(g_,cx_+11,yy+11,14,t["text"],"Glyph "+nm))
    k.append(ctl)
    k.append(rect("Escala",x+16,y+h-30,90,3,fill=t["text2"])); k.append(text("500 m",x+16,y+h-48,10,t["text2"],600))
    at="© OpenStreetMap contributors · MapLibre GL"; aw=twidth(at,10)+16
    k.append(rect("Atribución",x+w-aw,y+h-20,aw,20,fill=t["surface"],fop=0.85)); k.append(text(at,x+w-aw+8,y+h-17,10,t["text2"]))
    return f
