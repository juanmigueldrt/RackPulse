from lib import *
from data import *
W=1440; UH=34; DW=700
# ---------------- Shell (NavigationView WinUI 3) ----------------
NAVITEMS=[("locales","Locales","Pin",0),("racks","Racks","Rack",0),("outlets","Rosetas","WallOutlet",1),("endpoints","Equipos","Devices",1),
 ("redes","Redes","",0),("lan","LAN / VLAN",None,1),("wlan","WLAN (Wi-Fi)",None,1),("recursos","Recursos","",0),("actividad","Actividad / Logs","",0),
 ("sep",None,None,0),("libreria","Librería de dispositivos","",0),("proyectos","Proyectos","",0),("usuarios","Usuarios y permisos","",0),
 ("config","Configuración","",0),("pagos","Pagos y suscripciones","",0)]
PARENT={"outlets":"racks","endpoints":"racks","lan":"redes","wlan":"redes"}
def navicon(ic,x,y,s,c):
    return icon(ic,x,y,s,c) if ic in ICONS else glyph(ic,x,y+1,s-2,c,"Glyph")
def shell(th,X,Y,H,active,sid,links,name,compact=False):
    t=T[th]; k=[]; PW=48 if compact else 220
    k.append(rect("TitleBar",X,Y,W,32,fill=t["canvas"]))
    k.append(icon("Rack",X+14,Y+8,16,t["accent"],"AppIcon"))
    k.append(text("RackPulse",X+40,Y+8,12,t["text"],name="Title"))
    k.append(text("Acme Industrial S.L. · HQ Madrid",X+120,Y+8,12,t["text2"],name="Title/Proyecto"))
    for i,g in enumerate(["","",""]):
        k.append(glyph(g,X+W-138+i*46+17,Y+11,10,t["text"],name=["Minimizar","Maximizar","Cerrar"][i]))
    k.append(rect("NavigationView/Pane",X,Y+32,PW,H-32,fill=t["canvas"]))
    k.append(rect("NavigationView/ContentBorder",X+PW,Y+32,1,H-32,fill=t["border"]))
    par=PARENT.get(active)
    if compact:
        b=frame("PaneToggle (compacto)",X+8,Y+40,32,32,r=4); b["children"].append(glyph("",X+16,Y+49,14,t["text"],"Glyph Menu")); k.append(b)
        iy=Y+84
        for key,lab,ic,sub in NAVITEMS:
            if sub: continue
            if key=="sep": k.append(rect("Separador",X+10,iy+4,28,1,fill=t["border"])); iy+=10; continue
            sel=key==active or key==par
            it=frame(f"NavigationViewItem/{lab}"+(" (seleccionado)" if sel else ""),X+4,iy,40,36,fill=t["hover"] if sel else None,r=4,link=links.get(key))
            if sel: it["children"].append(rect("SelectionIndicator",X+5,iy+10,3,16,fill=t["accent"],r=1.5))
            it["children"].append(navicon(ic,X+16,iy+10,16,t["text"])); k.append(it); iy+=40
        b=frame("PaneFooter/ThemeToggle",X+8,Y+H-88,32,32,stroke=t["border"],r=6,link=links.get("theme"))
        b["children"].append(glyph("",X+17,Y+H-79,14,t["text"],"Glyph E790")); k.append(b)
        k.append(ellipse("Avatar",X+10,Y+H-46,28,28,fill=t["accent"])); k.append(text("LG",X+10,Y+H-39,11,t["on"],700,w=28,align="CENTER"))
        return frame(name,X,Y,W,H,fill=t["canvas"],children=k,id=sid)
    # Cabecera: organización / proyecto + búsqueda
    o=frame("Selector Organización / Proyecto",X+8,Y+40,204,44,stroke=t["border"],r=6,link=links.get("proyectos"))
    o["children"]+= [rect("OrgTile",X+16,Y+48,28,28,fill=t["accent"],r=6),text("AI",X+16,Y+54,12,t["on"],700,w=28,align="CENTER"),
                     text("Acme Industrial S.L.",X+52,Y+46,12,t["text"],600),text("Proyecto · HQ Madrid",X+52,Y+63,11,t["text2"]),
                     glyph("",X+190,Y+57,10,t["text2"],"Chevron")]
    k.append(o)
    sb=frame("AutoSuggestBox/Buscar (Ctrl+K)",X+8,Y+92,204,30,fill=t["surface"],stroke=t["border"],r=6)
    sb["children"]+= [glyph("",X+18,Y+100,12,t["text2"],"Glyph Search"),text("Buscar",X+38,Y+98,12,t["text2"]),
                      rect("Kbd",X+156,Y+97,48,20,stroke=t["border"],r=4),text("Ctrl+K",X+160,Y+100,10,t["text2"],family=MONO)]
    k.append(sb)
    iy=Y+132
    for key,lab,ic,sub in NAVITEMS:
        if key=="sep":
            k.append(rect("Separador",X+12,iy+8,196,1,fill=t["border"])); k.append(text("GESTIÓN Y CATÁLOGO",X+16,iy+16,10,t["text2"],600)); iy+=36; continue
        sel=key==active; rh=28 if sub else 32
        it=frame(f"NavigationViewItem/{lab}"+(" (seleccionado)" if sel else ""),X+4,iy,212,rh,fill=t["hover"] if sel else None,r=4,link=links.get(key))
        if sel: it["children"].append(rect("SelectionIndicator",X+6,iy+rh/2-8,3,16,fill=t["accent"],r=1.5))
        if sub: it["children"].append(text(lab,X+48,iy+6,13,t["text"] if sel else t["text2"],600 if sel else 400))
        else:
            it["children"].append(navicon(ic,X+18,iy+8,16,t["text"]))
            it["children"].append(text(lab,X+46,iy+7,13,t["text"],600 if (sel or key==par) else 400))
            if key=="redes": it["children"].append(glyph("",X+192,iy+11,10,t["text2"],"Chevron submenú"))
        k.append(it); iy+=rh+2
    lab="Tema claro" if th=="dark" else "Tema oscuro"
    b=frame("PaneFooter/ThemeToggle ("+lab+")",X+8,Y+H-100,204,32,stroke=t["border"],r=6,link=links.get("theme"))
    b["children"]+= [glyph("",X+20,Y+H-91,14,t["text"],"Glyph E790"),text(lab,X+46,Y+H-93,13,t["text"]),text("v0.2 · M2",X+150,Y+H-92,11,t["text2"],family=MONO)]
    k.append(b)
    p=frame("PaneFooter/Perfil",X+8,Y+H-60,204,44,r=6)
    p["children"]+= [ellipse("Avatar",X+14,Y+H-52,28,28,fill=t["accent"]),text("LG",X+14,Y+H-45,11,t["on"],700,w=28,align="CENTER"),
                     text("Laura Gómez",X+50,Y+H-55,12,t["text"],600),text("Administradora",X+50,Y+H-38,11,t["text2"])]
    k.append(p)
    return frame(name,X,Y,W,H,fill=t["canvas"],children=k,id=sid)

def header(th,x,y,title,count=None,crumb=None,crumb_link=None):
    t=T[th]; k=[]
    if crumb:
        b=frame("BackButton",x,y,32,32,r=6,link=crumb_link); b["children"].append(glyph("",x+9,y+9,14,t["text"],"Glyph E72B")); k.append(b)
        bc=frame("Breadcrumb/Racks",x+40,y+7,44,20,link=crumb_link); bc["children"].append(text("Racks",x+40,y+7,13,t["accent"],600)); k.append(bc)
        k.append(glyph("",x+86,y+10,10,t["text2"],"Chevron"))
        k.append(text(crumb,x+102,y+7,13,t["text2"]))
        y+=40
    k.append(text(title,x,y,20,t["text"],600,name="Header/Title"))
    if count: k.append(text(count,x+twidth(title,20,SEG,600)+14,y+7,13,t["text2"],name="Header/Count"))
    return k

def pill(label,x,y,color,th,fillop=0.16,size=11,mono=False):
    w=twidth(label,size,MONO if mono else SEG,600)+16
    return [rect("Pill",x,y,w,20,fill=color,fop=fillop,r=10),text(label,x+8,y+3,size,color,600,MONO if mono else SEG)],w

def card(name,x,y,w,h,th,**kw):
    t=T[th]; return frame(name,x,y,w,h,fill=t["surface"],stroke=t["border"],r=6,**kw)

# ---------------- Puertos y chasis ----------------
def port_node(th,p,x,y,w=14,h=11,ring=False):
    t=T[th]; st=p["state"]; out=[]
    nm=f"Port {p['n']} · {p['medium']} · {st}"+(" · PoE" if p.get("poe") and st=="up" else "")
    if st=="up": out.append(rect(nm,x,y,w,h,fill=t["up"],r=2))
    elif st=="down": out.append(rect(nm,x,y,w,h,fill=t["hole"],stroke=t["down"],sw=1.5,r=2))
    elif st=="disabled":
        out.append(rect(nm,x,y,w,h,fill=t["free"],fop=0.35,r=2)); out.append(rect("disabled-bar",x+2,y+h/2-0.75,w-4,1.5,fill=t["free"]))
    else: out.append(rect(nm,x,y,w,h,fill=t["hole"],stroke=t["free"],sw=1,r=2))
    if st=="up" and p.get("poe"): out.append(rect("PoE",x,y+h-2.5,w,2.5,fill=t["poe"],r=1))
    if p["medium"]=="SfpPlus" and st!="up": out.append(rect("SFP cage",x+3,y+3,w-6,h-6,stroke=t["free"],sw=1,r=1))
    if ring: out.append(rect("Hover ring",x-3,y-3,w+6,h+6,stroke=t["accent"],sw=2,r=4))
    return out

def chassis(th,d,x,y,selected=False,hover=None,link=None,name=None):
    t=T[th]; kind=d["kind"]; h=d["h"]*UH
    nrj=sum(1 for p in d['ports'] if p['medium']=='Rj45')
    label={"Switch":f"SwitchChassis/{nrj}p","PatchPanel":f"PatchPanelChassis/{d['h']}U-{nrj}p","Router":"RouterChassis/8p+2SFP"}[kind]
    f=frame(name or f"{label} · {d['name']} (U{d['pos']})",x,y+1,DW,h-2,fill=t["face"],stroke=t["accent"] if selected else t["border"],sw=2 if selected else 1,r=3,link=link)
    k=f["children"]
    for ex in (x+6,x+DW-12):
        k.append(ellipse("Screw",ex,y+h/2-3,6,6,fill=t["hole"],stroke=t["border"]))
    if kind=="PatchPanel": k.append(rect("Marca ámbar",x+16,y+5,4,h-10,fill=t["poe"],r=2))
    k.append(text(d["name"],x+26,y+(h/2-14 if d["h"]==1 else 18),11,t["text"],700,MONO))
    k.append(text(d["model"],x+26,y+(h/2+1 if d["h"]==1 else 34),9,t["text2"]))
    px=x+150; rj=[p for p in d["ports"] if p["medium"]=="Rj45"]; sf=[p for p in d["ports"] if p["medium"]=="SfpPlus"]
    def add(p,xx,yy,w=14):
        k.extend(port_node(th,p,xx,yy,w,11,ring=hover==p["n"]))
    if kind=="Switch":
        cols=len(rj)//2
        for p in rj:
            add(p,px+p["col"]*16+(p["col"]//6)*5,y+5+p["row"]*13)
        sx=px+cols*16+(cols//6)*5+12
        for i,p in enumerate(sf): add(p,sx+i*25,y+11.5,20)
        k.append(text("SFP+",sx+len(sf)*25+2,y+12,8,t["text2"],600))
    elif kind=="Router":
        for p in rj:
            gx=px+(p["n"]-1)*19; add(p,gx,y+5)
            k.append(text(str(p["n"]),gx,y+19,8,t["text2"],w=14,align="CENTER",family=MONO))
        sx=px+8*19+16
        for i,p in enumerate(sf):
            add(p,sx+i*34,y+5,20)
            k.append(text(f"{p['n']}·{'LAN' if i==0 else 'WAN'}",sx+i*34-4,y+19,8,t["text2"],600,w=28,align="CENTER"))
    else:
        for p in d["ports"]:
            gx=px+p["col"]*16+(p["col"]//6)*6
            yy=y+11.5 if d["h"]==1 else y+16+p["row"]*30
            add(p,gx,yy)
        if d["h"]==2:
            k.append(text("1–24",px+24*16+3*6+12,y+16,9,t["text2"],family=MONO)); k.append(text("25–48",px+24*16+3*6+12,y+46,9,t["text2"],family=MONO))
    return f

def rack_canvas(th,rack,x,y,sel=None,hover=None,links=None):
    t=T[th]; H=rack["H"]; links=links or {}
    cw=DW+2*44+32; ch=H*UH+72
    c=card(f"RackCanvas · {rack['name']} ({H}U)",x,y,cw,ch,th); k=c["children"]
    k.append(text("Vista frontal",x+16,y+14,13,t["text"],600))
    s=f"{H}U · numeración U1 abajo"
    k.append(text(s,x+cw-16-twidth(s,11),y+16,11,t["text2"]))
    rx=x+16; ry=y+48
    k.append(rect("Rack frame",rx,ry,DW+88,H*UH,fill=t["rail"],r=4))
    for u in range(H,0,-1):
        uy=ry+(H-u)*UH
        k.append(text(str(u),rx+2,uy+UH/2-7,10,t["text2"],w=26,align="RIGHT",family=MONO))
        k.append(text(str(u),rx+DW+88-28,uy+UH/2-7,10,t["text2"],w=26,align="LEFT",family=MONO))
        k.append(rect(f"U{u} (vacía)",rx+44,uy+1,DW,UH-2,fill=t["canvas"],fop=0.6 if th=="dark" else 1,r=2))
    for d in rack["devices"]:
        top=ry+(H-(d["pos"]+d["h"]-1))*UH
        k.append(chassis(th,d,rx+44,top,selected=d["name"]==sel,hover=hover if d["name"]==sel else None,link=links.get(d["name"])))
    return c

def port_xy(rack,x,y,dname,n):
    """Posición absoluta de un puerto dentro de rack_canvas en (x,y)."""
    H=rack["H"]; d=next(d for d in rack["devices"] if d["name"]==dname); p=next(p for p in d["ports"] if p["n"]==n)
    cx=x+16+44; top=y+48+(H-(d["pos"]+d["h"]-1))*UH; px=cx+150
    rj=[q for q in d["ports"] if q["medium"]=="Rj45"]
    if d["kind"]=="Switch":
        if p["medium"]=="Rj45": return px+p["col"]*16+(p["col"]//6)*5, top+5+p["row"]*13
        cols=len(rj)//2; i=n-len(rj)-1; return px+cols*16+(cols//6)*5+12+i*25, top+11.5
    if d["kind"]=="Router":
        if p["medium"]=="Rj45": return px+(n-1)*19, top+5
        return px+8*19+16+(n-9)*34, top+5
    return px+p["col"]*16+(p["col"]//6)*6, (top+11.5 if d["h"]==1 else top+16+p["row"]*30)

# ---------------- PortTraceTooltip ----------------
STATUS={"Complete":("Completa","up"),"MissingPatchCord":("Sin latiguillo","down"),"NoWallOutlet":("Sin roseta","down"),"NoEndpoint":("Sin equipo","down"),"Free":("Puerto libre","free")}
GHOST={"MissingPatchCord":[(0,"Switch","Sin latiguillo hacia switch")],"NoWallOutlet":[(2,"WallOutlet","Sin roseta de pared"),(3,"Pc","Sin equipo final")],"NoEndpoint":[(3,"Pc","Sin equipo final")]}
def hop_icon(h):
    if h["kind"]=="RackDevice": return h.get("dev_kind","Switch")
    if h["kind"]=="Endpoint": return h.get("ep_kind","Pc")
    return h["kind"]

def tooltip(th,x,y,tr,port_title,w=340,embedded=False,name=None):
    t=T[th]; k=[]; pad=14; cy=y+pad
    upl=tr.get("uplink"); c=tr["c"]
    lab,ck=("Uplink SFP+","accent") if upl else STATUS[c]
    k.append(text("TRAZA FÍSICA",x+pad,cy,10,t["text2"],600))
    pl,pw=pill(lab,x+w-pad-twidth(lab,11,SEG,600)-16,cy-3,t[ck],th); k+=pl
    cy+=18; k.append(text(port_title,x+pad,cy,14,t["text"],700,MONO)); cy+=30
    k.append(rect("Divider",x+pad,cy-8,w-2*pad,1,fill=t["border"]))
    seq=[("hop",dict(h)) for h in tr["hops"]]
    for pos,ic,msg in GHOST.get(c,[]):
        seq.insert(min(pos,len(seq)),("ghost",dict(icon=ic,title=msg)))
    if c=="Free" and not upl: seq.append(("ghost",dict(icon="PatchPanel",title="Sin cable conectado")))
    bad=t["free"] if c=="Free" else t["down"]
    prev_bottom=None; prev_ok=None
    for typ,h in seq:
        ok=typ=="hop"
        if prev_bottom is not None:
            if prev_ok and ok: k.append(rect("Enlace",x+pad+13,prev_bottom,2,cy-prev_bottom,fill=t["up"]))
            else:
                yy=prev_bottom
                while yy<cy-1: k.append(rect("Enlace ausente",x+pad+13,yy,2,min(3,cy-yy),fill=bad)); yy+=6
        k.append(rect("HopIcon",x+pad,cy,28,28,fill=t["hover"] if ok else None,stroke=None if ok else bad,sw=1,r=6,dash=None if ok else [3,2]))
        k.append(icon(hop_icon(h) if ok else h["icon"],x+pad+6,cy+6,16,t["text"] if ok else t["text2"]))
        tx=x+pad+40
        if ok:
            k.append(text(h["title"],tx,cy,12,t["text"],700,MONO))
            k.append(text(h["sub"],tx,cy+16,11,t["text2"]))
            hh=32
            if h["det"]:
                dx=tx; dy=cy+34
                for dtl in h["det"]:
                    fam=MONO if any(ch.isdigit() for ch in dtl) or dtl=="PoE" else SEG
                    dw=twidth(dtl,10,fam)+12
                    if dx+dw>x+w-pad: dx=tx; dy+=22
                    k.append(rect("Chip",dx,dy,dw,18,stroke=t["border"],r=4)); k.append(text(dtl,dx+6,dy+3,10,t["text2"],family=fam)); dx+=dw+6
                hh=dy-cy+20
        else:
            k.append(text(h["title"],tx,cy+6,12,bad,600)); hh=28
        prev_bottom=cy+28; prev_ok=ok; cy+=max(hh,28)+14
    if tr["warn"]:
        k.append(rect("WarningBanner",x+pad,cy,w-2*pad,32,fill=t["down"],fop=0.14,r=6))
        k.append(icon("Warning",x+pad+10,cy+8,16,t["down"])); k.append(text(tr["warn"],x+pad+34,cy+8,12,t["down"],600)); cy+=32+pad
    elif c=="Free" and not upl:
        k.append(text("No hay cadena física: el puerto está libre.",x+pad,cy,11,t["text2"])); cy+=16+pad
    else: cy+=4
    return frame(name or ("PortTraceTooltip" if not embedded else "PortTrace (incrustado)"),x,y,w,cy-y,fill=t["elev"],stroke=t["border"],r=6,effects=None if embedded else shadow(t["shadow"]),children=k)

def legend(th,x,y,w):
    t=T[th]; c=card("Leyenda de puertos",x,y,w,238,th); k=c["children"]
    k.append(text("Leyenda",x+16,y+14,14,t["text"],600))
    rows=[("up",False,"Rj45","Enlace activo · traza completa"),("up",True,"Rj45","Activo con PoE (barra ámbar)"),("down",False,"Rj45","Cableado · traza incompleta"),("free",False,"Rj45","Libre, sin cable"),("disabled",False,"Rj45","Deshabilitado"),("up",False,"SfpPlus","SFP+ 10GbE")]
    for i,(st,poe,m,l) in enumerate(rows):
        yy=y+46+i*26
        k+=port_node(th,dict(n=0,state=st,poe=poe,medium=m),x+16,yy+2,20 if m=="SfpPlus" else 14,11)
        k.append(text(l,x+46,yy,12,t["text"]))
    yy=y+46+6*26; k.append(rect("Marca ámbar",x+21,yy,4,14,fill=t["poe"],r=2)); k.append(text("Patch panel (marca ámbar)",x+46,yy,12,t["text"]))
    return c

def kv(th,x,y,rows,size=12,col2=120):
    t=T[th]; k=[]
    for i,(a,b) in enumerate(rows):
        k.append(text(a,x,y+i*24,size,t["text2"]))
        mono=any(ch.isdigit() for ch in b) and not b.startswith(("Sí","No"))
        k.append(text(b,x+col2,y+i*24,size,t["text"],400 if mono else 600,MONO if mono else SEG))
    return k

def button(th,x,y,label,primary=False,link=None,glyph_ch=None,w=None,name=None):
    t=T[th]; w=w or twidth(label,13,SEG,600)+(48 if glyph_ch else 28)
    b=frame(name or f"Button/{'Primary' if primary else 'Subtle'} · {label}",x,y,w,32,fill=t["accent"] if primary else None,stroke=t["accent"] if primary else t["border"],r=6,link=link)
    tx=x+14
    if glyph_ch: b["children"].append(glyph(glyph_ch,x+12,y+9,14,t["on"] if primary else t["text"])); tx=x+34
    b["children"].append(text(label,tx,y+7,13,t["on"] if primary else t["text"],600 if primary else 400))
    return b

def searchbox(th,x,y,w,value=None,placeholder="Buscar",link=None):
    t=T[th]
    b=frame("AutoSuggestBox/Buscar"+(" (con texto)" if value else ""),x,y,w,32,fill=t["surface"],stroke=t["accent"] if value else t["border"],r=6,link=link)
    b["children"].append(text(value or placeholder,x+12,y+7,13,t["text"] if value else t["text2"]))
    if value: b["children"].append(glyph("",x+w-58,y+10,12,t["text2"],"Glyph Clear"))
    b["children"].append(glyph("",x+w-30,y+9,14,t["text2"],"Glyph Search"))
    if value: b["children"].append(rect("Focus underline",x+1,y+30,w-2,2,fill=t["accent"]))
    return b

def combo(th,x,y,w,label):
    t=T[th]; b=frame(f"ComboBox/{label}",x,y,w,32,fill=t["surface"],stroke=t["border"],r=6)
    b["children"].append(text(label,x+12,y+7,13,t["text"])); b["children"].append(glyph("",x+w-28,y+10,12,t["text2"],"Glyph Chevron"))
    return b

def toggle(th,x,y,label,on=False):
    t=T[th]; k=[]
    k.append(rect("ToggleSwitch/Track",x,y+6,40,20,fill=t["accent"] if on else None,stroke=None if on else t["text2"],r=10))
    k.append(ellipse("ToggleSwitch/Knob",x+(24 if on else 5),y+11 if on else y+11,10 if not on else 12,10 if not on else 12,fill=t["on"] if on else t["text2"]))
    k.append(text(label,x+50,y+7,13,t["text"]))
    return group(f"ToggleSwitch/{label}",k)
