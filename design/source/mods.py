# Pantallas de los 10 módulos ampliados (GATE-00)
from comp import *
from data import RACKS, DEV, ENDPOINTS, OUTLETS, resolve, KIND_LABEL
from ui import STATUS
TITLES2={"loc_map":"Locales · Mapa (OSM) + tooltip de localización","loc_floor":"Locales · Plano de planta / Editor de local","rack_floor":"Racks · Rack en plano (MDF / RACK-CPD-01)",
 "rack_editor":"Racks · Editor de Rack (Frontal) + PortTraceTooltip","rack_editor_back":"Racks · Editor de Rack (Trasero)","net_vlan":"Redes · LAN y VLAN",
 "net_vlan_modal":"Redes · Modal Crear / Editar LAN-VLAN","net_wlan":"Redes · WLAN (Wi-Fi)","net_assign":"Redes · Asignación de puertos cableados y WLAN",
 "res_devices":"Recursos · Dispositivos","res_ports":"Recursos · Puertos y Conexiones","activity":"Actividad / Logs (Auditoría)","lib":"Librería de dispositivos",
 "lib_modal":"Librería · Modal Editor de dispositivos","projects":"Proyectos · Listado + Crear","project_detail":"Proyectos · Detalle de proyecto",
 "users":"Usuarios y permisos","users_modal":"Usuarios · Modal Añadir usuario","settings":"Configuración · Apariencia + Mapa libre","settings_io":"Configuración · Importar y Exportar",
 "billing":"Pagos y suscripciones · Asistencia 24x7","billing_client":"Pagos · Ficha de cliente (trato especial + local)",
 "loc_cable":"Locales · Edición de local — Trazado de cable UTP ortogonal (L 90°)"}
COMPACT={"loc_cable","loc_floor","rack_floor","rack_editor","rack_editor_back","net_assign"}
H2=900
R42,R24=RACKS
def S(th,k): return SID[(th,k)]

def dev_counts():
    hq=sum(1 for e in ENDPOINTS if not e["loc"].startswith("Planta 1"))+len(R42["devices"])
    p1=sum(1 for e in ENDPOINTS if e["loc"].startswith("Planta 1"))+len(R24["devices"])
    return hq,p1
HQN,P1N=dev_counts()
LOCALES=[dict(name="Sede Central (HQ)",code="HQ",addr="Calle de Alcalá 120, 28009 Madrid",pisos=3,hab=18,dev=HQN,rack="RACK-CPD-01 · 42U",st=("Operativo","up"),u=0.47,v=0.64),
         dict(name="Planta 1 / Producción (P1)",code="P1",addr="Calle de Alcalá 120, planta 1 · Nave producción",pisos=1,hab=6,dev=P1N,rack="RACK-P1-01 · 24U",st=("Operativo","up"),u=0.22,v=0.80),
         dict(name="Almacén Norte (ALM)",code="ALM",addr="Av. de Manoteras 18, 28050 Madrid",pisos=1,hab=4,dev=9,rack="Sin rack asignado",st=("Pendiente de documentar","poe"),u=0.70,v=0.12)]

# ------------------------------------------------------------------
def editor_topbar(th,X,Y,parts,title,links=None,saved=True,right=None):
    t=T[th]; k=crumbs(th,X+64,Y+42,parts,links)
    k.append(text(title,X+64,Y+62,18,t["text"],600,name="Header/Title"))
    if saved:
        k.append(glyph(G["check"],X+W-130,Y+62,12,t["up"],"Glyph guardado")); k.append(text("Guardado",X+W-112,Y+59,13,t["up"],600,name="Indicador Guardado"))
    k.append(rect("Divider",X+49,Y+96,W-49,1,fill=t["border"]))
    return k

def side_panel(th,x,y,w,h,title,sub=None):
    t=T[th]; c=frame("Panel derecho · "+title,x,y,w,h,fill=t["surface"]); k=c["children"]
    k.append(rect("Borde",x,y,1,h,fill=t["border"]))
    k.append(text(title,x+20,y+16,12,t["text2"],700)); k.append(iconbtn(th,x+w-44,y+8,G["more"],tip="Más"))
    if sub: k.append(text(sub,x+20,y+36,15,t["text"],700,MONO))
    return c,k

def floor_left_palette(th,X,Y,y0,items,title,sub,w=220):
    t=T[th]; x=X+49; c=frame("Panel izquierdo · "+title,x,y0,w,H2-y0+Y,fill=t["surface"]); k=c["children"]
    k.append(rect("Borde",x+w-1,y0,1,H2-y0+Y,fill=t["border"]))
    k.append(text(title,x+16,y0+14,14,t["text"],600)); k.append(text(sub,x+16,y0+34,11,t["text2"],w=w-32))
    k.append(searchbox(th,x+16,y0+62,w-32,None,"Buscar"))
    for i,(lab,kind) in enumerate(items):
        yy=y0+106+i*40
        it=frame(f"Paleta/{lab} (arrastrable)",x+12,yy,w-24,34,stroke=t["border"],r=6,fill=t["canvas"])
        it["children"]+= [devicon(kind,x+24,yy+9,16,t["text2"]),text(lab,x+50,yy+8,13,t["text"]),glyph("",x+w-40,yy+11,11,t["text2"],"Glyph arrastrar")]
        k.append(it)
    return c

def toolrail(th,x,y,tools):
    t=T[th]; f=frame("Herramientas del lienzo",x,y,44,len(tools)*40+8,fill=t["elev"],stroke=t["border"],r=8,effects=shadow(t["shadow"],2,8))
    for i,tl in enumerate(tools):
        g_,tip,act=tl[:3]; lk=tl[3] if len(tl)>3 else None
        if g_=="|": f["children"].append(rect("Divider",x+8,y+4+i*40+19,28,1,fill=t["border"])); continue
        f["children"].append(iconbtn(th,x+6,y+6+i*40,g_,active=act,tip=tip,link=lk,name=f"Herramienta/{tip}"))
    return f

def bottom_dock(th,x,y,w,h,tabs_items,active,rows=None,cols=None):
    t=T[th]; c=frame("Panel acoplado · DISPOSITIVOS Y CONEXIONES",x,y,w,h,fill=t["surface"]); k=c["children"]
    k.append(rect("Borde",x,y,w,1,fill=t["border"]))
    k.append(glyph("",x+14,y+12,13,t["text2"],"Glyph panel")); k.append(text("DISPOSITIVOS Y CONEXIONES",x+38,y+11,12,t["text"],700))
    k.append(iconbtn(th,x+w-44,y+4,"",tip="Expandir"))
    if tabs_items:
        tx=x+14
        for it in tabs_items:
            sel=it==active; tw=twidth(it,11,SEG,700)+20
            k.append(rect("Tab "+it,tx,y+38,tw,22,fill=t["text"] if sel else None,r=11)); k.append(text(it,tx+10,y+41,11,t["canvas"] if sel else t["text2"],700)); tx+=tw+6
    if rows:
        xs=[]; cx=x+16
        for lab,cw in cols: xs.append(cx); cx+=cw
        for (lab,cw),cx in zip(cols,xs): k.append(text(lab,cx,y+70,11,t["text2"],600))
        k.append(rect("Divider",x+8,y+88,w-16,1,fill=t["border"]))
        for i,r in enumerate(rows):
            ry=y+94+i*26
            for v,cx in zip(r,xs): k.append(text(v,cx,ry,12,t["text"],400,MONO if any(ch.isdigit() for ch in v) and len(v)<22 else SEG))
    return c

# ------------------------------------------------------------------ LOCALES
def scr_loc_map(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","HQ Madrid","Locales"],"Locales","3 locales",{"HQ Madrid":S(th,"project_detail")})
    sk,sw_=seg(th,cx+cw-330,Y+76,["Mapa","Lista"],"Mapa",{"Lista":S(th,"res_devices")}); k+=sk
    k.append(button(th,cx+cw-160,Y+75,"Añadir local",primary=True,glyph_ch=G["add"],w=160))
    my=Y+124; mh=440
    pins=[(L["name"],L["u"],L["v"],i==0,1 if i<2 else 0) for i,L in enumerate(LOCALES)]
    k.append(osm_map(th,cx,my,cw,mh,pins,{LOCALES[0]["name"]:S(th,"loc_floor"),LOCALES[1]["name"]:S(th,"loc_floor")}))
    # tooltip de localización
    L=LOCALES[0]; px,py=cx+cw*L["u"],my+mh*L["v"]-40; tw_,th_=330,206; tx,ty=px-tw_/2,py-th_-14
    tt=frame("Tooltip de localización · Sede Central (HQ)",tx,ty,tw_,th_,fill=t["elev"],stroke=t["border"],r=8,effects=shadow(t["shadow"],6,20)); kk=tt["children"]
    kk.append(rect("IconTile",tx+14,ty+14,36,36,fill=t["accent"],fop=0.14,r=6)); kk.append(icon("Pin",tx+22,ty+22,20,t["accent"]))
    kk.append(text(L["name"],tx+60,ty+12,15,t["text"],700)); kk.append(text(L["addr"],tx+60,ty+33,11,t["text2"],w=tw_-74))
    pl,_=pill(L["st"][0],tx+14,ty+62,t[L["st"][1]],th); kk+=pl
    pl,_=pill("RACK-CPD-01",tx+100,ty+62,t["text2"],th,0.12,11,True); kk+=pl
    for j,(lab,v) in enumerate([("Pisos",L["pisos"]),("Habitaciones",L["hab"]),("Dispositivos",L["dev"])]):
        bx=tx+14+j*102; kk.append(text(str(v),bx,ty+94,20,t["text"],700,MONO)); kk.append(text(lab,bx,ty+122,11,t["text2"]))
    kk.append(button(th,tx+14,ty+156,"Abrir plano",primary=True,glyph_ch=G["map"],link=S(th,"loc_floor"),w=150))
    kk.append(button(th,tx+172,ty+156,"Ver racks",glyph_ch="",link=S(th,"racks"),w=144))
    k.append(tt); k.append(tri(px-9,ty+th_-1,"d",t["elev"],18))
    # tarjetas
    cy=Y+580; cwid=(cw-32)/3
    for i,L in enumerate(LOCALES):
        x=cx+i*(cwid+16); c=frame(f"Tarjeta de local · {L['name']}"+(" (seleccionada)" if i==0 else ""),x,cy,cwid,300,fill=t["surface"],stroke=t["accent"] if i==0 else t["border"],sw=2 if i==0 else 1,r=8,link=S(th,"loc_floor") if i<2 else None); kk=c["children"]
        kk.append(rect("IconTile",x+16,cy+16,40,40,fill=t["accent"],fop=0.14,r=6)); kk.append(icon("Pin",x+26,cy+26,20,t["accent"]))
        kk.append(text(L["name"],x+68,cy+16,15,t["text"],700)); kk.append(text(L["addr"],x+68,cy+38,11,t["text2"],w=cwid-84))
        pl,_=pill(L["st"][0],x+16,cy+72,t[L["st"][1]],th); kk+=pl
        for j,(lab,v) in enumerate([("Pisos",L["pisos"]),("Habitaciones",L["hab"]),("Dispositivos",L["dev"])]):
            bx=x+16+j*(cwid-32)/3; kk.append(text(str(v),bx,cy+104,22,t["text"],700,MONO)); kk.append(text(lab,bx,cy+134,11,t["text2"]))
        kk.append(rect("Divider",x+16,cy+160,cwid-32,1,fill=t["border"]))
        kk.append(icon("Rack",x+16,cy+174,16,t["text2"])); kk.append(text(L["rack"],x+40,cy+174,12,t["text"],600,MONO))
        kk.append(button(th,x+16,cy+212,"Abrir plano",primary=i<2,glyph_ch=G["map"],link=S(th,"loc_floor") if i<2 else None,w=130))
        kk.append(button(th,x+154,cy+212,"Racks",glyph_ch=None,link=S(th,"racks"),w=80)); kk.append(iconbtn(th,x+cwid-48,cy+212,G["more"],tip="Más acciones"))
        kk.append(text("Actualizado 27/11/2026 · Laura Gómez" if i<2 else "Creado 20/11/2026 · Iván Ruiz",x+16,cy+262,11,t["text2"]))
        k.append(c)

PALETTE=[("Access Point","AccessPoint"),("Cámara","IpCamera"),("Desktop","Pc"),("ISP Uplink","Isp"),("Laptop","Laptop"),("Teléfono","Phone"),("Impresora","Printer"),("Rack","Rack"),("Switch","Switch"),("Roseta de telecom.","WallOutlet")]
def scr_loc_floor(th,X,Y,k):
    t=T[th]
    k+=editor_topbar(th,X,Y,["Locales","Sede Central (HQ)","P0 · Planta baja"],"Sede Central (HQ) — Plano de planta",{"Locales":S(th,"loc_map")})
    sk,_=seg(th,X+560,Y+56,["P0","P1","P2"],"P0",{"P1":S(th,"loc_floor")}); k+=sk
    k.append(button(th,X+680,Y+55,"Planta",glyph_ch=G["add"],w=96)); k.append(button(th,X+784,Y+55,"Dispositivo",primary=True,glyph_ch=G["add"],w=130))
    k.append(floor_left_palette(th,X,Y,Y+97,PALETTE,"Dispositivos","Arrastra al plano para colocarlo."))
    px=X+270; pw=W-270-340; py=Y+97; ph=H2-97-40
    fp,pos=floorplan(th,px,py,pw,ph,vp=(-0.09,-0.04,1.11,1.08),links={"RACK-CPD-01":S(th,"rack_floor"),"AP01":S(th,"net_assign")})
    k.append(fp)
    k.append(toolrail(th,px+14,py+14,[("RectTool","Dibujar habitación rectangular",True),("PolyTool","Dibujar habitación poligonal",False),(G["eth"],"Trazar cable UTP (90° L)",False,S(th,"loc_cable")),("|","",0),(G["zin"],"Zoom +",False),(G["zout"],"Zoom −",False),(G["fit"],"Ajustar",False),("|","",0),(G["undo"],"Deshacer",False),(G["redo"],"Rehacer",False)]))
    ctip=frame("Tooltip · Trazar cable UTP (90° L)",px+64,py+102,222,26,fill=t["elev"],stroke=t["border"],r=13,link=S(th,"loc_cable")); ctip["children"].append(text("Cable UTP · trazado ortogonal (L 90°)",px+76,py+108,11,t["text"],600)); k.append(ctip)
    rx,ry=pos["RACK-CPD-01"]
    hint=frame("Sugerencia · clic en el rack",rx-105,ry+44,210,26,fill=t["accent"],r=13); hint["children"].append(text("Clic en RACK-CPD-01 → Rack en plano",rx-93,ry+50,11,t["on"],600)); k.append(hint)
    k.append(bottom_dock(th,px,Y+H2-40,pw,40,None,None))
    k[-1]["children"].append(text("14 dispositivos · 11 cables UTP ortogonales (líneas rectas + codos 90° en L) · 3 APs",px+260,Y+H2-29,12,t["text2"]))
    c,kk=side_panel(th,X+W-340,Y+97,340,H2-97,"CONFIGURACIÓN DE PLANTA"); x0=X+W-320; fw=300; yy=Y+140
    for lab,val,req,kind in [("ID","P0",True,None),("Nivel","0",False,None),("Nombre","Planta baja",False,None),("Responsable","Laura Gómez",False,"combo")]:
        fk,hh=field(th,x0,yy,fw,lab,val,req,kind=kind); kk+=fk; yy+=hh-4
    kk.append(text("Plano",x0,yy,12,t["text"],600))
    dz=frame("Zona de carga · Reemplazar plano",x0,yy+20,fw,64,stroke=t["border"],dash=[5,4],r=6)
    dz["children"]+= [glyph(G["imp"],x0+fw/2-8,yy+30,16,t["text2"]),text("Reemplazar plano (PNG, JPG, WEBP)",x0,yy+52,12,t["text2"],w=fw,align="CENTER")]; kk.append(dz); yy+=96
    kk+=slider(th,x0,yy,fw,"Opacidad",80); yy+=50; kk+=slider(th,x0,yy,fw,"Contraste",100); yy+=50
    kk.append(button(th,x0,yy,"Reescalar plano",glyph_ch=G["fit"],w=fw)); yy+=46
    fk,hh=field(th,x0,yy,fw,"Notas","Plano revisado tras la reforma de 2026. CPD con acceso controlado por tarjeta.",kind="multi",h=60); kk+=fk
    k.append(c)

# ---- Edición de local · Trazado de cable UTP ortogonal (clic-mover-clic, codos 90° en "L") ----
def scr_loc_cable(th,X,Y,k):
    from comp import ortho, VLANC
    t=T[th]; WIFI=VLANC[th]["wifi"]; CCTV=VLANC[th]["cctv"]
    k+=editor_topbar(th,X,Y,["Locales","Sede Central (HQ)","P0 · Planta baja","Trazado UTP"],"Sede Central (HQ) — Edición de local",{"Locales":S(th,"loc_map"),"Sede Central (HQ)":S(th,"loc_floor"),"P0 · Planta baja":S(th,"loc_floor")},saved=False)
    sk,_=seg(th,X+560,Y+56,["P0","P1","P2"],"P0",{"P1":S(th,"loc_floor"),"P2":S(th,"loc_floor")}); k+=sk
    k.append(button(th,X+680,Y+55,"Planta",glyph_ch=G["add"],w=96)); k.append(button(th,X+784,Y+55,"Dispositivo",primary=True,glyph_ch=G["add"],w=130))
    k.append(glyph(G["edit"],X+W-200,Y+62,12,t["poe"],"Glyph editando")); k.append(text("Editando · sin guardar",X+W-182,Y+59,13,t["poe"],600,name="Indicador edición"))
    k.append(floor_left_palette(th,X,Y,Y+97,PALETTE,"Dispositivos","Arrastra al plano para colocarlo."))
    px=X+270; pw=W-270-340; py=Y+97; ph=H2-97-40
    cvbg=t["hover"] if th=="light" else "#171A20"
    cv=frame("Lienzo · Plano de planta (Edición de local)",px,py,pw,ph,fill=cvbg,clip=True); ck=cv["children"]
    gx=px
    while gx<px+pw: ck.append(rect("Rejilla",gx,py,1,ph,fill=t["border"],fop=0.35)); gx+=20
    gy=py
    while gy<py+ph: ck.append(rect("Rejilla",px,gy,pw,1,fill=t["border"],fop=0.35)); gy+=20
    PX0,PY0=px+20,py+92
    def P(u,v): return (PX0+u,PY0+v)
    ROOMS_=[("SALA CPD / MDF",0,0,200,225),("RECEPCIÓN",200,0,215,225),("SALA REUNIONES",415,0,375,225),("PASILLO",0,225,790,90),("OFICINA ABIERTA",0,315,555,344),("ZONA IMPRESIÓN",555,315,235,344)]
    for nm,u,v,w_,h_ in ROOMS_:
        a=P(u,v); hl=nm=="SALA REUNIONES"
        ck.append(rect("Habitación · "+nm,a[0],a[1],w_,h_,fill=t["surface"],fop=0.9,stroke=t["accent"] if hl else t["text2"],sw=2))
        ck.append(text(nm,a[0]+8,a[1]+6,10,t["accent"] if hl else t["text2"],700))
    for u,v,w_,h_ in [(150,223,36,4),(300,223,36,4),(620,223,40,4),(198,170,4,34),(430,313,36,4),(700,313,36,4),(553,560,4,36)]:
        a=P(u,v); ck.append(rect("Puerta (hueco en muro)",a[0],a[1],w_,h_,fill=cvbg))
    # ---- haz de cables desde RACK-CPD-01: carriles paralelos con 1 px libre entre bordes (paso = w+1), curvas anidadas ----
    WC,WA=2,3
    VORD=["A/02","A/03","AP-01","A/05","PRN-01","CAM-01","A/04","A/06","A/01","AP-02"]      # bajadas, de izquierda a derecha
    WD={d:(WA if d=="A/04" else WC) for d in VORD}
    xs={}; x=0
    for i,d in enumerate(VORD):
        if i: x+=WD[VORD[i-1]]/2+1+WD[d]/2
        xs[d]=x
    off=100-x/2; xs={d:v+off for d,v in xs.items()}
    LORD=list(reversed(VORD[2:]))                                                       # carriles del pasillo, de arriba abajo
    ys={}; y=0
    for i,d in enumerate(LORD):
        if i: y+=WD[LORD[i-1]]/2+1+WD[d]/2
        ys[d]=y
    yoff=270-y/2; ys={d:v+yoff for d,v in ys.items()}
    TGT={"A/01":(380,34),"AP-02":(330,150),"A/06":(520,40),"CAM-01":(750,None),"PRN-01":(660,520),"A/05":(300,615),"AP-01":(280,470)}
    COLC={"A/01":t["accent"],"AP-02":WIFI,"A/06":t["accent"],"CAM-01":CCTV,"PRN-01":t["up"],"A/05":t["accent"],"AP-01":WIFI,"A/02":t["accent"],"A/03":t["accent"]}
    CAB=[("A/02",[(xs["A/02"],139),(xs["A/02"],420),(30,420)],COLC["A/02"]),("A/03",[(xs["A/03"],139),(xs["A/03"],560),(30,560)],COLC["A/03"])]
    for d,(tx_,tv) in TGT.items():
        pts=[(xs[d],139),(xs[d],ys[d]),(tx_,ys[d])]+([(tx_,tv)] if tv is not None else [])
        CAB.append((d,pts,COLC[d]))
    SOL=[(xs["A/04"],139),(xs["A/04"],ys["A/04"]),(430,ys["A/04"])]; LIVE=[(430,ys["A/04"]),(700,ys["A/04"]),(700,92)]
    def L(pts): return sum(abs(a[0]-b[0])+abs(a[1]-b[1]) for a,b in zip(pts,pts[1:]))
    SC=16.4/(L(SOL)+L(LIVE))
    def m(pts): return f"{L(pts)*SC:.1f}".replace(".",",")
    for nm,pts,c_ in CAB:
        ck+=ortho([P(*p) for p in pts],c_,WC,name=f"Cable UTP conectado (ortogonal 90° L · carril 1 px) · RACK-CPD-01 → {nm} · {m(pts)} m")
    ck+=ortho([P(*p) for p in SOL],t["accent"],WA,name="Trazo UTP activo · tramos rectos fijados (clic)")
    ck+=ortho([P(*p) for p in LIVE],t["accent"],WA,name="Trayectoria viva · sigue al ratón sin arrastrar (L automática H→V)",dash=[9,5])
    cx_,cy_=P(xs["A/04"],ys["A/04"])
    ck.append(ellipse("Vértice 90° (L) fijado",cx_-6,cy_-6,12,12,stroke=t["poe"],sw=2))
    ax_,ay_=P(430,ys["A/04"]); ck.append(rect("Punto fijado (clic)",ax_-5,ay_-5,10,10,fill=t["accent"],stroke=t["canvas"],sw=2,r=2))
    lx_,ly_=P(700,ys["A/04"])
    ck.append(ellipse("Codo L automático (vivo)",lx_-6,ly_-6,12,12,stroke=t["poe"],sw=2,dash=[3,2]))
    pl,_=pill("L auto H→V · 90°",lx_-112,ly_+26,t["poe"],th,0.2,10); ck+=pl
    ck.append(rect("Guía codo auto",lx_-1,ly_+8,2,18,fill=t["poe"],op=0.6))
    DEV_=[("RACK-CPD-01 / MDF","Rack",100,120),("A/01","WallOutlet",380,34),("AP-02","AccessPoint",330,150),("A/06","WallOutlet",520,40),("A/04","WallOutlet",700,46),
          ("CAM-01","IpCamera",765,ys["CAM-01"]),("A/02","WallOutlet",30,420),("A/03","WallOutlet",30,560),("A/05","WallOutlet",300,615),("AP-01","AccessPoint",280,470),("PRN-01","Printer",660,520)]
    LNK={"RACK-CPD-01 / MDF":S(th,"rack_floor"),"A/04":S(th,"loc_floor")}
    for d,kind,u,v in DEV_:
        cx,cy=P(u,v); israck=kind=="Rack"; s=38 if israck else 30; dest=d=="A/04"
        if dest:
            ck.append(ellipse("Imán Snap · Roseta A/04",cx-26,cy-26,52,52,fill=t["accent"],fop=0.12,stroke=t["accent"],sw=2,dash=[5,4]))
        if israck:
            ck.append(ellipse("Anillo origen activo (halo)",cx-36,cy-36,72,72,fill=t["accent"],fop=0.12,stroke=t["accent"],sw=1.5,dash=[4,3]))
            ck.append(ellipse("Anillo origen activo",cx-28,cy-28,56,56,stroke=t["accent"],sw=3))
        g=frame(f"Dispositivo en plano · {d}"+(" (origen)" if israck else " (destino · snap)" if dest else ""),cx-s/2,cy-s/2,s,s,fill=t["accent"] if israck or dest else t["elev"],stroke=t["accent"] if dest else t["text2"],sw=2 if dest else 1.5,r=6 if israck else s/2,link=LNK.get(d))
        g["children"].append(devicon(kind,cx-s*0.3,cy-s*0.3,s*0.6,t["on"] if israck or dest else t["text"])); ck.append(g)
        lw=twidth(d,10,MONO)+10; ly=cy+s/2+4
        if d=="A/06":
            ck.append(rect("Etiqueta",cx+20,cy-8,lw,16,fill=t["canvas"],fop=0.9,r=3)); ck.append(text(d,cx+25,cy-7,10,t["text"],700,MONO)); continue
        if d=="A/01": ly=cy-s/2-20
        if d=="A/04": ly=cy-s/2-12; lw=lw
        if israck: ly=cy+s/2+40;
        if d=="A/04":
            ck.append(rect("Etiqueta",cx+30,cy-8,lw,16,fill=t["canvas"],fop=0.9,r=3)); ck.append(text(d,cx+35,cy-7,10,t["accent"],700,MONO)); continue
        if israck:
            ck.append(rect("Etiqueta",cx+38,cy-32,lw,16,fill=t["canvas"],fop=0.9,r=3)); ck.append(text(d,cx+43,cy-31,10,t["text"],700,MONO)); continue
        ck.append(rect("Etiqueta",cx-lw/2,ly,lw,16,fill=t["canvas"],fop=0.9,r=3)); ck.append(text(d,cx-lw/2+5,ly+1,10,t["text"],700,MONO))
    for nm,(u,v) in [("A/01",(386,165)),("AP-02",(250,190)),("A/06",(528,180)),("CAM-01",(705,228)),("PRN-01",(668,410)),("A/05",(308,520)),("AP-01",(190,420)),("A/02",(100,396)),("A/03",(100,520))]:
        pts,c_=next((p,c) for n,p,c in CAB if n==nm); lab=f"{nm} · {m(pts)} m"
        x_,y_=P(u,v); w_=twidth(lab,9,MONO)+12
        ck.append(rect("Etiqueta tramo",x_,y_,w_,16,fill=t["canvas"],stroke=c_,r=8)); ck.append(text(lab,x_+6,y_+2,9,c_,700,MONO,name="Etiqueta tramo/metros"))
    def callout(lab,u,v,c_,num):
        x_,y_=P(u,v); w_=twidth(lab,11,SEG,600)+40
        f_=frame("Callout · "+lab,x_,y_,w_,24,fill=t["elev"],stroke=c_,r=12,effects=shadow(t["shadow"],2,8))
        f_["children"]+= [ellipse("Nº",x_+4,y_+3,18,18,fill=c_),text(str(num),x_+4,y_+5,10,t["on"],700,w=18,align="CENTER"),text(lab,x_+28,y_+5,11,t["text"],600)]
        ck.append(f_)
    callout("1. Punto inicio fijado (clic)",8,58,t["accent"],1)
    callout("2. Codo 90° (L) fijado",100,342,t["poe"],2)
    callout("3. Trayectoria viva · sigue al ratón",430,140,t["accent"],3)
    cxa,cya=P(700,92); dx_,dy_=P(700,62)
    ck+=ortho([(cxa+16,cya-4),(cxa+16,dy_+4)],t["accent"],1.5,name="Guía Snap → Roseta A/04",dash=[2,3])
    sx_,sy_=P(560,64); pl,_=pill("Snap → Roseta A/04",sx_,sy_,t["accent"],th,0.18,10); ck+=pl
    hud="Siguiendo ratón · Sin arrastrar · L 90° auto (H→V) · 16,4 m"; hw=twidth(hud,11,SEG,600)+34; hx,hy=cxa-hw-12,cya+8
    hf=frame("HUD cursor · "+hud,hx,hy,hw,26,fill=t["text"],r=6,effects=shadow(t["shadow"],4,12))
    hf["children"]+= [ellipse("Pulso",hx+10,hy+9,8,8,fill=t["up"]),text(hud,hx+24,hy+6,11,t["canvas"],600,name="HUD texto")]; ck.append(hf)
    arrow="M0 0 L0 18 L4.6 13.6 L7.6 20.4 L10.4 19.2 L7.4 12.6 L13.4 12.6 Z"
    def cur(x_,y_,s_,c_,nm):
        return {"id":nid(),"type":"VECTOR","name":nm,"absoluteBoundingBox":bb(x_,y_,13.4*s_,20.4*s_),"size":{"x":13.4*s_,"y":20.4*s_},"fills":[paint(c_)],"fillGeometry":[{"path":scale_path(arrow,s_),"windingRule":"NONZERO"}]}
    ck.append(cur(cxa-2.2,cya-3.6,1.36,"#000000" if th=="dark" else "#FFFFFF","Cursor · contorno"))
    ck.append(cur(cxa,cya,1.0,"#FFFFFF" if th=="dark" else "#13151A","Cursor de ratón (sin botón pulsado)"))
    lx,ly=P(330,335); lg=frame("Leyenda · cables UTP",lx,ly,215,147,fill=t["elev"],stroke=t["border"],r=8); lk=lg["children"]
    lk.append(text("CABLES UTP · SOLO H/V + CODOS 90° (L)",lx+10,ly+8,9,t["text2"],700))
    for i,(c_,lab,dsh) in enumerate([(t["accent"],"VLAN 10 — Datos (rosetas)",0),(WIFI,"VLAN 20 — Wi-Fi (APs PoE+)",0),(t["up"],"VLAN 30 — Impresión",0),(CCTV,"VLAN 40 — CCTV (PoE)",0),(t["accent"],"Trayectoria viva (en curso)",1),(t["text2"],"Haz paralelo · 1 px entre cables",2)]):
        yy=ly+30+i*19
        if dsh==2: lk.extend([rect("m",lx+10,yy+3,20,2,fill=COLC["A/02"]),rect("m",lx+10,yy+6,20,2,fill=WIFI),rect("m",lx+10,yy+9,20,2,fill=t["up"])])
        elif dsh: lk.extend([rect("m",lx+10,yy+6,8,3,fill=c_),rect("m",lx+22,yy+6,8,3,fill=c_)])
        else: lk.append(rect("m",lx+10,yy+6,20,3,fill=c_))
        lk.append(text(lab,lx+38,yy,11,t["text"]))
    ck.append(lg)
    ix,iy=P(568,578); inset=frame("Detalle haz · zoom ×4 · separación 1 px",ix,iy,212,74,fill=t["elev"],stroke=t["border"],r=8,clip=True); ik=inset["children"]
    ik.append(text("ZOOM ×4 · HAZ EN PASILLO",ix+10,iy+6,9,t["text2"],700))
    yy_=iy+24
    for c_,wd in [(WIFI,2),(t["accent"],2),(t["accent"],3),(CCTV,2),(t["up"],2)]:
        ik.append(rect("Cable ×4",ix+10,yy_,120,wd*4,fill=c_)); yy_+=wd*4+4
    ik.append(rect("Cota 1 px",ix+136,iy+32,1,4,fill=t["poe"])); ik.append(text("1 px libre\nentre bordes\n0 solapes",ix+142,iy+24,10,t["text"],600,lh=13))
    ck.append(inset)
    tb=frame("Barra de herramientas del lienzo",px,py,pw,44,fill=t["surface"]); tk=tb["children"]; tk.append(rect("Borde",px,py+43,pw,1,fill=t["border"]))
    tx=px+10
    for g_,lab,act,lk_ in [("","Seleccionar",False,S(th,"loc_floor")),("RectTool","Habitación",False,S(th,"loc_floor")),(G["eth"],"Trazar cable UTP (90° L)",True,None),(G["wifi"],"Enlace Wi-Fi",False,None)]:
        bw=twidth(lab,12,SEG,700 if act else 400)+42
        b=frame(f"Herramienta/{lab}"+(" (activa)" if act else ""),tx,py+6,bw,32,fill=t["accent"] if act else None,fop=0.16 if act else None,stroke=t["accent"] if act else None,sw=1.5,r=6,link=lk_)
        cc=t["accent"] if act else t["text"]
        b["children"].extend([devicon(g_,tx+10,py+14,16,cc) if g_ in ICONS else glyph(g_,tx+10,py+15,14,cc,"Glyph"),text(lab,tx+32,py+14,12,cc,700 if act else 400)])
        tk.append(b); tx+=bw+6
    tk.append(rect("Divider",tx+2,py+12,1,20,fill=t["border"])); tx+=10
    for g_,tip in [(G["zin"],"Zoom +"),(G["zout"],"Zoom −"),(G["fit"],"Ajustar"),(G["undo"],"Deshacer"),(G["redo"],"Rehacer")]:
        tk.append(iconbtn(th,tx,py+6,g_,tip=tip)); tx+=34
    ck.append(tb)
    s1="Modo clic-mover-clic (sin mantener pulsado)"; s2=" · Ortogonal 90° (L) · L automática (H→V / V→H) · [Clic] Fijar codo/Conectar · [Esc] Cancelar"
    w1=twidth(s1,11,SEG,700); w2=twidth(s2,11,SEG,400); sw_=w1+w2+40; spx=px+(pw-sw_)/2
    sp=frame("Estado · Modo clic-mover-clic (sin mantener pulsado)",spx,py+54,sw_,28,fill=t["elev"],stroke=t["accent"],r=14,effects=shadow(t["shadow"],2,8))
    sp["children"].extend([ellipse("Activo",spx+12,py+64,8,8,fill=t["accent"]),text(s1,spx+26,py+61,11,t["accent"],700),text(s2,spx+26+w1,py+61,11,t["text"])])
    ck.append(sp)
    k.append(cv)
    k.append(bottom_dock(th,px,Y+H2-40,pw,40,None,None))
    k[-1]["children"].append(text("11 dispositivos · 9 cables UTP ortogonales (0 diagonales) · 1 trazo en curso → A/04",px+260,Y+H2-29,12,t["text2"]))
    c,kk=side_panel(th,X+W-340,Y+97,340,H2-97,"TRAZADO DE CABLE UTP","UTP-P1-A04"); x0=X+W-320; fw=300; yy=Y+97+62
    st=frame("Estado · Trazando",x0,yy,fw,34,fill=t["poe"],fop=0.14,r=6); st["children"].extend([ellipse("Pulso",x0+12,yy+13,8,8,fill=t["poe"]),text("Trazando trayectoria (esperando clic destino)",x0+28,yy+9,12,t["poe"],700)]); kk.append(st); yy+=46
    def row(lab,val,x_,w_,mono=False,accent=False,chev=False,ico=None):
        out=[text(lab,x_,yy,11,t["text2"],600)]
        b=frame("Campo · "+lab,x_,yy+16,w_,30,fill=t["canvas"],stroke=t["accent"] if accent else t["border"],sw=1.5 if accent else 1,r=4); bk=b["children"]; tx_=x_+10
        if ico: bk.append(devicon(ico,x_+8,yy+23,16,t["accent"] if accent else t["text2"])); tx_=x_+30
        bk.append(text(val,tx_,yy+23,11 if mono else 12,t["text"],600 if mono else 400,MONO if mono else SEG))
        if chev: bk.append(glyph(G["chevd"],x_+w_-20,yy+27,9,t["text2"]))
        out.append(b); return out
    kk.extend(row("Origen","RACK-CPD-01 · PP-01 · P14",x0,fw,True,ico="Rack")); yy+=54
    kk.extend(row("Destino","Roseta A/04 · Sala Reuniones (hover/snap)",x0,fw,accent=True,ico="WallOutlet")); yy+=54
    kk.extend(row("Tipo de cable","Cat6A UTP",x0,145,chev=True)); kk.extend(row("VLAN","VLAN 10 — Datos",x0+155,145,chev=True)); yy+=54
    kk.extend(row("Modo de enrutado","Ortogonal 90° — Líneas rectas y curvas en “L”",x0,fw,chev=True)); yy+=54
    kk.extend(row("Orientación L","Automática (H→V / V→H) · ahora H→V",x0,fw,accent=False,chev=False)); yy+=50
    kk.append(text("Se invierte sola según el movimiento del ratón (perpendicular al último tramo).",x0,yy,10,t["text2"],w=fw,lh=13)); yy+=34
    kk.extend(row("Separación paralela","1 px · Cero solapamiento",x0,fw,True)); yy+=54
    kk.append(text("Longitud acumulada",x0,yy,11,t["text2"],600)); kk.append(text("Codos en L",x0+175,yy,11,t["text2"],600))
    kk.append(text("16,4 m / máx. 90 m",x0,yy+16,14,t["text"],700,MONO)); kk.append(text("2 vértices 90°",x0+175,yy+16,14,t["text"],700,MONO))
    kk.append(rect("Longitud/Track",x0,yy+42,160,5,fill=t["border"],r=2.5)); kk.append(rect("Longitud/Fill",x0,yy+42,160*16.4/90,5,fill=t["up"],r=2.5)); yy+=58
    kk.extend(row("Etiqueta","UTP-P1-A04",x0,fw,True)); yy+=56
    gd=frame("Mini guía · paso a paso",x0,yy,fw,104,fill=t["accent"],fop=0.08,stroke=t["accent"],r=6); gk=gd["children"]
    gk.append(text("CÓMO TRAZAR · SIN MANTENER PULSADO",x0+12,yy+10,10,t["accent"],700))
    for i,(lab,done) in enumerate([("1) Clic en origen",True),("2) Mueve el ratón libremente",True),("3) Clic para fijar codo L o conectar destino",False)]):
        y2=yy+28+i*24
        gk.append(ellipse("Paso",x0+12,y2,18,18,fill=t["up"] if done else t["accent"])); gk.append(text("✓" if done else "3",x0+12,y2+2,10,t["on"],700,w=18,align="CENTER"))
        gk.append(text(lab,x0+38,y2+1,12,t["text"],700 if not done else 400))
    kk.append(gd); yy+=114
    kk.append(button(th,x0,yy,"Cancelar (Esc)",link=S(th,"loc_floor"),w=145)); kk.append(button(th,x0+155,yy,"Conectar a A/04",primary=True,glyph_ch=G["link"],link=S(th,"loc_floor"),w=145)); yy+=40
    kk.append(button(th,x0,yy,"Rack en plano",glyph_ch=G["map"],link=S(th,"rack_floor"),w=145)); kk.append(button(th,x0+155,yy,"Editor de Rack",glyph_ch=G["edit"],link=S(th,"rack_editor"),w=145))
    k.append(c)

def scr_rack_floor(th,X,Y,k):
    t=T[th]
    k+=editor_topbar(th,X,Y,["Locales","Sede Central (HQ)","P0","CPD · MDF"],"MDF / RACK-CPD-01 — Rack en plano",{"Locales":S(th,"loc_map"),"Sede Central (HQ)":S(th,"loc_floor"),"P0":S(th,"loc_floor")})
    k.append(floor_left_palette(th,X,Y,Y+97,PALETTE,"Dispositivos","Arrastra al plano para colocarlo."))
    px=X+270; pw=W-270-340; py=Y+97; ph=H2-97-40
    fp,pos=floorplan(th,px,py,pw,ph,vp=(-0.12,-0.02,0.66,0.66),sel="RACK-CPD-01",focus="CPD · MDF",links={"RACK-CPD-01":S(th,"rack_editor")})
    k.append(fp)
    k.append(toolrail(th,px+14,py+14,[("RectTool","Dibujar habitación rectangular",False),("PolyTool","Dibujar habitación poligonal",False),("|","",0),(G["zin"],"Zoom +",True),(G["zout"],"Zoom −",False),(G["fit"],"Ajustar",False)]))
    rx,ry=pos["RACK-CPD-01"]
    fb=frame("Barra flotante del pin · MDF / RACK-CPD-01",rx-20,ry-92,300,44,fill=t["elev"],stroke=t["border"],r=8,effects=shadow(t["shadow"],4,14))
    fb["children"]+= [icon("Rack",rx-8,ry-80,18,t["accent"]),text("MDF / RACK-CPD-01",rx+16,ry-80,13,t["text"],700,MONO)]
    eb=button(th,rx+168,ry-86,"Editar Rack",primary=True,glyph_ch=G["edit"],link=S(th,"rack_editor"),w=106,name="Button/Primary · Editar Rack (Access Rack Editor)"); fb["children"].append(eb)
    k.append(fb); k.append(tri(rx-2,ry-49,"d",t["elev"],14))
    k.append(bottom_dock(th,px,Y+H2-40,pw,40,None,None)); k[-1]["children"].append(text("RACK-CPD-01 · 11 trazas UTP ortogonales 90° (L) (APs, cámaras, rosetas, ISP)",px+260,Y+H2-29,12,t["text2"]))
    c,kk=side_panel(th,X+W-340,Y+97,340,H2-97,"CONFIGURACIÓN DE DISPOSITIVO","RACK-CPD-01"); x0=X+W-320; fw=300; yy=Y+170
    kk.append(button(th,x0,yy,"Configurar rack",primary=True,glyph_ch="Rack" if False else G["edit"],link=S(th,"rack_editor"),w=fw,name="Button/Primary · Configurar rack (destacado)")); yy+=48
    for lab,val,kind in [("Unidades U","42",None),("Fabricante","APC by Schneider Electric",None),("Modelo","NetShelter SX AR3100",None),("N.º Serie","ES1834003721",None)]:
        fk,hh=field(th,x0,yy,fw,lab,val,kind=kind,mono=lab in("Unidades U","N.º Serie")); kk+=fk; yy+=hh-6
    fk,hh=field(th,x0,yy,145,"Fecha compra","12/03/2024",kind="date"); kk+=fk
    fk,_=field(th,x0+155,yy,145,"Inicio operación","02/04/2024",kind="date"); kk+=fk; yy+=hh
    kk.append(text("Fotos",x0,yy,12,t["text"],600))
    kk.append(rect("Foto rack (miniatura)",x0,yy+20,64,64,fill=t["hover"],stroke=t["border"],r=6)); kk.append(icon("Rack",x0+18,yy+34,28,t["text2"]))
    dz=frame("Subir fotos",x0+74,yy+20,fw-74,64,stroke=t["border"],dash=[5,4],r=6); dz["children"]+= [glyph(G["imp"],x0+74+(fw-74)/2-8,yy+30,16,t["text2"]),text("Subir fotos",x0+74,yy+54,12,t["text2"],w=fw-74,align="CENTER")]; kk.append(dz); yy+=98
    fk,_=field(th,x0,yy,fw,"Notas","Rack principal del CPD. Doble alimentación (SAI A/B).",kind="multi",h=56); kk+=fk
    k.append(c)

# ---- Editor de Rack ----
RACK_PALETTE=[("Cable Manager",""),("Firewall",G["shield"]),("Gateway",G["globe"]),("Patch Panel","PatchPanel"),("Patchbox","PatchPanel"),("Bandeja Rack",""),("Router","Router"),("Servidor",""),("Switch","Switch"),("UPS","")]
def pxy(d,n,cx,top):
    p=next(p for p in d["ports"] if p["n"]==n); px=cx+150; rj=[q for q in d["ports"] if q["medium"]=="Rj45"]
    if d["kind"]=="Switch":
        if p["medium"]=="Rj45": return px+p["col"]*16+(p["col"]//6)*5+7, top+5+p["row"]*13+5
        cols=len(rj)//2; i=n-len(rj)-1; return px+cols*16+(cols//6)*5+12+i*25+10, top+11.5+5
    if d["kind"]=="Router":
        if p["medium"]=="Rj45": return px+(n-1)*19+7, top+10
        return px+8*19+16+(n-9)*34+10, top+10
    return px+p["col"]*16+(p["col"]//6)*6+7, (top+17 if d["h"]==1 else top+21+p["row"]*30)

def scr_rack_editor(th,X,Y,k,back=False):
    t=T[th]; r=R42; UMAX,UMIN=42,28
    k+=editor_topbar(th,X,Y,["Locales","Sede Central (HQ)","P0","CPD · MDF","RACK-CPD-01"],"Main Distribution Frame — Editor de Rack",{"Locales":S(th,"loc_map"),"Sede Central (HQ)":S(th,"loc_floor"),"CPD · MDF":S(th,"rack_floor")})
    k.append(floor_left_palette(th,X,Y,Y+97,RACK_PALETTE,"Paleta de Rack","Arrastra a una U libre.",w=190))
    px=X+240; pw=W-240-300; cy0=Y+97; dockH=200
    k.append(rect("Lienzo",px,cy0,pw,H2-97-dockH,fill=t["canvas"]))
    k.append(toolrail(th,px+10,cy0+56,[(G["zin"],"Zoom +",False),(G["zout"],"Zoom −",False),(G["fit"],"Ajustar",False),(G["flip"],"Voltear",False),("|","",0),(G["undo"],"Deshacer",False),(G["redo"],"Rehacer",False)]))
    sk,_=seg(th,px+62,cy0+12,["Frontal (Front)","Trasero (Back)"],"Trasero (Back)" if back else "Frontal (Front)",{"Frontal (Front)":S(th,"rack_editor"),"Trasero (Back)":S(th,"rack_editor_back")},name="Selector Frontal / Trasero"); k+=sk
    # Rack
    rx=px+62; ry=cy0+56; nU=UMAX-UMIN+1; cx=rx+30
    k.append(rect("Rack frame (U42–U27 visibles · scroll)",rx,ry,DW+44,nU*UH,fill=t["rail"],r=4))
    for u in range(UMAX,UMIN-1,-1):
        uy=ry+(UMAX-u)*UH
        k.append(text(str(u),rx+2,uy+UH/2-7,10,t["text2"],w=24,align="RIGHT",family=MONO))
        k.append(rect(f"U{u} (vacía)",cx,uy+1,DW,UH-2,fill=t["canvas"],fop=0.6 if th=="dark" else 1,r=2))
    tops={}
    for d in r["devices"]:
        if d["pos"]<UMIN: continue
        top=ry+(UMAX-(d["pos"]+d["h"]-1))*UH; tops[d["name"]]=top
        if not back: k.append(chassis(th,d,cx,top,selected=d["name"]=="SW-Core-01",hover=14 if d["name"]=="SW-Core-01" else None))
        else:
            h=d["h"]*UH; f=frame(f"Vista trasera · {d['name']} (U{d['pos']})",cx,top+1,DW,h-2,fill=t["face"],stroke=t["border"],r=3); kk=f["children"]
            kk.append(text(d["name"],cx+DW-150,top+(h/2-7),11,t["text"],700,MONO))
            if d["kind"]=="PatchPanel":
                kk.append(rect("Marca ámbar",cx+DW-20,top+5,4,h-10,fill=t["poe"],r=2))
                kk.append(text("Regleta IDC 110 · cableado horizontal → rosetas "+("A/01–A/24" if d["name"]=="PP-01" else "B/01–B/24" if d["name"]=="PP-02" else "C/01–C/48"),cx+16,top+h/2-7,10,t["text2"]))
                for j in range(12): kk.append(rect("Haz de cables",cx+330+j*14,top+6,8,h-12,fill=t["accent"],fop=0.35,r=2))
            else:
                for j in range(2):
                    kk.append(rect(f"PSU {j+1}",cx+16+j*96,top+5,86,h-10,fill=t["hole"],stroke=t["border"],r=2)); kk.append(text(f"PSU {j+1} · {'A' if j==0 else 'B'}",cx+24+j*96,top+h/2-7,10,t["up"],600,MONO))
                for j in range(4): kk.append(ellipse("Ventilador",cx+230+j*28,top+h/2-11,22,22,fill=t["hole"],stroke=t["text2"]))
                kk.append(rect("Puerto consola",cx+360,top+h/2-6,20,12,fill=t["hole"],stroke=t["text2"],r=2)); kk.append(text("CONSOLE · MGMT",cx+388,top+h/2-6,9,t["text2"],600))
            k.append(f)
    # Latiguillos / rutas
    def P(dn,n): return pxy(DEV[dn][1],n,cx,tops[dn])
    xr=cx+DW+16
    if not back:
        for (a,pa,b,pb,c_) in [("SW-Core-01",14,"PP-01",14,t["accent"]),("SW-Core-01",1,"PP-01",1,t["up"]),("SW-Core-01",2,"PP-01",2,t["up"]),("SW-Core-01",13,"PP-01",13,t["up"]),("SW-Core-02",3,"PP-03",3,t["up"]),("SW-Access-01",5,"PP-03",29,t["up"])]:
            (x1,y1),(x2,y2)=P(a,pa),P(b,pb); ym=max(y1,y2)+6
            k.append(line([(x1,y1),(x1,y1+4),(x2,y2-4),(x2,y2)],c_,2.5 if c_==t["accent"] else 1.6,name=f"Latiguillo {a} p{pa} → {b} p{pb}",op=1 if c_==t["accent"] else 0.8))
        for (a,pa,lab,yy) in [("RT-Edge-01",10,"OUTBOUND",ry-2),("SW-Core-01",51,"TO BACK",ry+30)]:
            x1,y1=P(a,pa); k.append(line([(x1,y1),(x1,y1-8),(xr,y1-8),(xr+20,yy+9)],t["poe"],2,name=f"Ruta {a} p{pa} → {lab}"))
            tw_=twidth(lab,10,SEG,700)+16; k.append(rect("Etiqueta ruta "+lab,xr+20,yy,tw_,18,fill=t["text"],r=3)); k.append(text(lab,xr+28,yy+2,10,t["canvas"],700))
        # tooltip de traza
        x1,y1=P("SW-Core-01",14)
        k.append(rect("Hover ring puerto 14",x1-10,y1-8,20,16,stroke=t["accent"],sw=2,r=4))
        k.append(rect("Puntero del tooltip",x1-1,y1+8,2,14,fill=t["accent"]))
        k.append(tooltip(th,x1-60,y1+22,resolve("SW-Core-01",14),"SW-Core-01 · Puerto 14",w=320,name="PortTraceTooltip (hover puerto 14 en el Editor)"))
    else:
        k.append(rect("PDU-A (vertical)",rx-26,ry,14,nU*UH,fill=t["hole"],stroke=t["border"],r=3)); k.append(rect("PDU-B (vertical)",cx+DW+6,ry,14,nU*UH,fill=t["hole"],stroke=t["border"],r=3))
        k.append(text("PDU-A",rx-34,ry+nU*UH+6,10,t["text2"],700)); k.append(text("PDU-B",cx+DW,ry+nU*UH+6,10,t["text2"],700))
        for dn in ["RT-Edge-01","SW-Core-01","SW-Core-02","SW-Access-01"]:
            yy=tops[dn]+UH/2; k.append(line([(cx+16,yy),(rx-12,yy)],t["poe"],1.6,name=f"Alimentación {dn} → PDU-A")); k.append(line([(cx+190,yy),(cx+190,yy+4),(cx+DW+6,yy+4)],t["poe"],1.6,name=f"Alimentación {dn} → PDU-B",op=0.7))
        lab="TO FRONT"; tw_=twidth(lab,10,SEG,700)+16; k.append(rect("Etiqueta ruta",xr+20,ry,tw_,18,fill=t["text"],r=3)); k.append(text(lab,xr+28,ry+2,10,t["canvas"],700))
        k.append(text("Vista trasera · PSU A/B, ventilación y regletas IDC · rutas «TO FRONT» = latiguillos de la vista frontal",px+330,cy0+19,12,t["text2"]))
    # Dock inferior
    if not back:
        cols=[("ID",80),("Nombre",170),("Lado",90),("Unidad",80),("Tipo",130),("Puertos",120),("Creado",150)]
        rows=[["RT01","RT-Edge-01","Frontal","42","Router","8 + 2 SFP+","07/10/2026 06:00"],["SW01","SW-Core-01","Frontal","38","Switch","48 + 4 SFP+","07/10/2026 06:00"],["SW02","SW-Core-02","Frontal","37","Switch","48 + 4 SFP+","07/10/2026 06:00"],["A","PP-01","Frontal","35","Patch Panel","24","07/10/2026 06:00"]]
        k.append(bottom_dock(th,px,Y+H2-dockH,pw,dockH,["DISPOSITIVOS","CONEXIONES","VLANS"],"DISPOSITIVOS",rows,cols))
    else:
        cols=[("Origen",180),("Patch panel",140),("Roseta",100),("Destino",200),("Estado",120),("VLAN",80)]
        rows=[["SW-Core-01 · p14","PP-01 · p14","R-114","PC-REC-002","Completa","20"],["SW-Core-01 · p1","PP-01 · p1","R-101","CAM-Entrada-01","Completa","30"],["SW-Core-01 · p24","PP-01 · p24","—","—","Sin roseta","—"],["SW-Core-01 · p49","—","—","SW-Core-02 · p49","Uplink SFP+","trunk"]]
        k.append(bottom_dock(th,px,Y+H2-dockH,pw,dockH,["DISPOSITIVOS","CONEXIONES","VLANS"],"CONEXIONES",rows,cols))
    # Sidebar derecho
    c,kk=side_panel(th,X+W-300,Y+97,300,H2-97,"CONFIGURACIÓN DEL RACK","HQ/P0/CPD/MDF"); x0=X+W-284; fw=268; yy=Y+164
    kk+=section_label(th,x0,yy,"AJUSTES",fw); yy+=20
    for lab,val,req,kind in [("ID","RACK-CPD-01",True,None),("Nombre","Main Distribution Frame",False,None),("Responsable","Laura Gómez",False,"combo")]:
        fk,hh=field(th,x0,yy,fw,lab,val,req,kind=kind,mono=lab=="ID"); kk+=fk; yy+=hh-8
    fk,hh=field(th,x0,yy,90,"Unidades U","42",mono=True); kk+=fk; fk,_=field(th,x0+100,yy,fw-100,"Fabricante / Modelo","APC · AR3100"); kk+=fk; yy+=hh-4
    kk+=section_label(th,x0,yy,"FOTOS",fw); yy+=20
    for j in range(2): kk.append(rect("Foto",x0+j*70,yy,60,60,fill=t["hover"],stroke=t["border"],r=6)); kk.append(icon("Rack",x0+j*70+16,yy+14,28,t["text2"]))
    dz=frame("Subir fotos",x0+140,yy,fw-140,60,stroke=t["border"],dash=[5,4],r=6); dz["children"]+= [glyph(G["imp"],x0+140+(fw-140)/2-8,yy+10,16,t["text2"]),text("Subir fotos",x0+140,yy+34,11,t["text2"],w=fw-140,align="CENTER")]; kk.append(dz); yy+=76
    kk+=section_label(th,x0,yy,"NOTAS",fw); yy+=20
    rb=frame("Reglas (aviso operativo)",x0,yy,fw,150,fill=t["poe"],fop=0.14,stroke=t["poe"],r=6); rk=rb["children"]
    rk+= [icon("Warning",x0+12,yy+12,18,t["poe"]),text("Reglas",x0+38,yy+11,16,t["text"],700),
          text("• Consultar con Laura Gómez antes de parchear cualquier puerto del CPD.",x0+14,yy+42,12,t["text"],w=fw-28,lh=17),
          text("• Etiquetar el latiguillo en ambos extremos y registrar el cambio en Actividad.",x0+14,yy+80,12,t["text"],w=fw-28,lh=17)]
    eb=frame("Editar reglas",x0+14,yy+122,60,18); eb["children"]+= [glyph(G["edit"],x0+14,yy+124,11,t["accent"]),text("Editar",x0+30,yy+122,12,t["accent"],600)]; rk.append(eb)
    kk.append(rb); k.append(c)

# ------------------------------------------------------------------ REDES
VLANS=[("Default LAN","LAN","1","10.1.0.0/24","10.1.0.1","#9AA2AF"),("Gestión (MGMT)","VLAN","99","10.1.99.0/24","10.1.99.1","#8B5CF6"),("Wi-Fi Corporativa (APs)","VLAN","10","10.1.10.0/24","10.1.10.1","#3D8BFF"),
       ("Usuarios / Puestos","VLAN","20","10.1.20.0/24","10.1.20.1","#00C853"),("Cámaras CCTV","VLAN","30","10.1.30.0/24","10.1.30.1","#FF7A45"),("Guest VLAN","VLAN","3","10.3.0.0/22","10.3.0.1","#F5B400"),
       ("IoT VLAN","VLAN","2","10.2.0.0/24","10.2.0.1","#14B8A6"),("VoIP","VLAN","40","10.1.40.0/24","10.1.40.1","#EC4899"),("Producción P1 (OT)","VLAN","50","10.5.0.0/24","10.5.0.1","#A3A635")]
def net_head(th,X,Y,k,active):
    t=T[th]; cx=X+244
    k+=page_head(th,cx,Y+48,["Acme Industrial","HQ Madrid","Redes",active],"Redes",None,{"Redes":S(th,"net_vlan")})
    k+=tabs(th,cx,Y+108,["LAN / VLAN","WLAN (Wi-Fi)"],active,{"LAN / VLAN":S(th,"net_vlan"),"WLAN (Wi-Fi)":S(th,"net_wlan")})
    k.append(rect("Divider",cx,Y+144,1172,1,fill=t["border"]))

def scr_net_vlan(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172; net_head(th,X,Y,k,"LAN / VLAN")
    k.append(searchbox(th,cx,Y+160,320,None,"Buscar por nombre, VLAN ID o subred"))
    k.append(button(th,cx+cw-330,Y+160,"Exportar",glyph_ch=G["export"],w=110)); k.append(button(th,cx+cw-210,Y+160,"Añadir LAN / VLAN",primary=True,glyph_ch=G["add"],link=S(th,"net_vlan_modal"),w=210))
    cols=[("Nombre",250),("Tipo",80),("Número de red / VLAN ID",190),("Subred / CIDR",150),("Gateway",120),("Creado",115),("Actualizado",115),("Acciones",130)]
    rows=[]; rl={}
    for i,(n,tp,vid,cidr,gw,c_) in enumerate(VLANS):
        rows.append([dict(t=n,k="dot",c=c_),dict(t=tp,k="pill",c="accent" if tp=="VLAN" else "text2"),dict(t=vid,k="mono",w=700),dict(t=cidr,k="mono"),dict(t=gw,k="mono"),dict(t="07/10/2026",k="mono"),dict(t="2"+str(i%8)+"/11/2026",k="mono"),
                     dict(k="act",items=[(G["topo"],S(th,"res_ports"),"Topología"),(G["info"],None,"Detalles"),(G["edit"],S(th,"net_vlan_modal"),"Editar"),(G["dele"],None,"Eliminar")])])
    k.append(table(th,cx,Y+208,cw,cols,rows,hov=4,rh=44,name="DataGrid · LAN / VLAN",pager=f"1–{len(VLANS)} de {len(VLANS)} redes",rowlinks={4:S(th,"net_vlan_modal")}))

def scr_net_vlan_modal(th,X,Y,k):
    t=T[th]; scr_net_vlan(th,X,Y,k)
    mk,d=modal(th,X,Y,H2,620,580,"Editar LAN / VLAN","Cámaras CCTV · creada el 07/10/2026 por Laura Gómez",close_link=S(th,"net_vlan")); dx,dy=d["absoluteBoundingBox"]["x"],d["absoluteBoundingBox"]["y"]; kk=d["children"]
    x0=dx+24; fw=572; yy=dy+86
    fk,hh=field(th,x0,yy,fw,"Nombre","Cámaras CCTV",True,focus=True); kk+=fk; yy+=hh
    kk.append(text("Tipo *",x0,yy,12,t["text"],600)); sk,_=seg(th,x0,yy+20,["LAN","VLAN"],"VLAN"); kk+=sk
    fk,_=field(th,x0+200,yy,170,"Número VLAN ID","30",True,mono=True); kk+=fk; fk,_=field(th,x0+386,yy,186,"Subred CIDR","10.1.30.0/24",True,mono=True); kk+=fk; yy+=hh
    fk,_=field(th,x0,yy,280,"Gateway","10.1.30.1",mono=True); kk+=fk
    kk.append(text("DHCP",x0+296,yy,12,t["text"],600)); kk.append(toggle(th,x0+296,yy+20,"Activo · 10.1.30.100 – 10.1.30.250",on=True)); yy+=hh
    kk.append(text("Color identificador",x0,yy,12,t["text"],600))
    for j,(n,_,_,_,_,c_) in enumerate(VLANS):
        sx=x0+j*38; kk.append(ellipse("Color "+n,sx,yy+22,28,28,fill=c_,stroke=t["text"] if c_=="#FF7A45" else None,sw=2))
        if c_=="#FF7A45": kk.append(glyph(G["check"],sx+7,yy+29,13,"#FFFFFF","Glyph check"))
    yy+=66
    fk,hh=field(th,x0,yy,fw,"Notas","VLAN aislada para CCTV. Grabador NVR en CPD (10.1.30.5). Sin salida a Internet salvo NTP.",kind="multi",h=96); kk+=fk
    kk.append(button(th,dx+620-24-260,dy+580-52,"Cancelar",link=S(th,"net_vlan"),w=120)); kk.append(button(th,dx+620-24-130,dy+580-52,"Guardar",primary=True,glyph_ch=G["save"],link=S(th,"net_vlan"),w=130))
    k+=mk

WLANS=[("ACME-Corp","10 - Wi-Fi Corporativa","accent","WPA3-Enterprise · 2.4 / 5 / 6 GHz"),("ACME-Guest","3 - Guest VLAN","poe","WPA2-PSK · portal cautivo · 2.4 / 5 GHz"),("ACME-IoT","2 - IoT VLAN","up","WPA2-PSK · 2.4 GHz"),
       ("ACME-VoIP","40 - VoIP","accent","WPA3-Personal · 5 GHz"),("ACME-OT-P1","50 - Producción P1 (OT)","text2","WPA2-Enterprise · 5 GHz · oculto")]
def scr_net_wlan(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172; net_head(th,X,Y,k,"WLAN (Wi-Fi)")
    k.append(searchbox(th,cx,Y+160,320,None,"Buscar por SSID o VLAN"))
    k.append(button(th,cx+cw-300,Y+160,"Exportar",glyph_ch=G["export"],w=110)); k.append(button(th,cx+cw-180,Y+160,"Añadir WLAN",primary=True,glyph_ch=G["add"],w=180))
    cols=[("SSID",200),("VLAN",230),("Seguridad / Banda",300),("APs",60),("Creado",115),("Actualizado",115),("Acciones",130)]
    rows=[[dict(t=s,k="icon",i="AccessPoint",w=700,mono=True),dict(t=v,k="pill",c=c),sec,dict(t=str([3,3,2,3,1][i]),k="mono"),dict(t="07/10/2026",k="mono"),dict(t=f"2{i+2}/11/2026",k="mono"),
           dict(k="act",items=[(G["topo"],S(th,"net_assign"),"Asignar en plano"),(G["info"],None,"Detalles"),(G["edit"],None,"Editar"),(G["dele"],None,"Eliminar")])] for i,(s,v,c,sec) in enumerate(WLANS)]
    k.append(table(th,cx,Y+208,cw,cols,rows,hov=1,rh=48,name="DataGrid · WLAN",pager="1–5 de 5 redes Wi-Fi",rowlinks={0:S(th,"net_assign"),1:S(th,"net_assign")}))
    nt=card2(th,"Nota · vínculo VLAN",cx,Y+580,cw,64); nt["children"]+=[glyph(G["info"],cx+16,Y+604,14,t["accent"]),text("Cada SSID se vincula a una VLAN existente (badge). Clic en una fila o en «Asignar en plano» para asignarla a los puertos inalámbricos de un AP sobre el plano.",cx+40,Y+602,13,t["text2"])]
    k.append(nt)

def scr_net_assign(th,X,Y,k):
    t=T[th]
    k+=editor_topbar(th,X,Y,["Locales","Sede Central (HQ)","P0","Recepción"],"Asignación de puertos · AP01",{"Locales":S(th,"loc_map"),"Sede Central (HQ)":S(th,"loc_floor")})
    k.append(floor_left_palette(th,X,Y,Y+97,PALETTE,"Dispositivos","Arrastra al plano para colocarlo."))
    px=X+270; pw=W-270-380; py=Y+97; ph=H2-97
    fp,pos=floorplan(th,px,py,pw,ph,vp=(0.14,0.0,0.42,0.48),sel="AP01",focus="Recepción",traces=[("A/01","AP01"),("RACK-CPD-01","A/01"),("RACK-CPD-01","PC-REC-001")],wireless=[("AP01",150)])
    k.append(fp)
    (ax,ay)=pos["AP01"]
    for (lx,ly,lab,c_) in [(ax+60,ay-70,"wlan0 · 5 GHz · ACME-Corp / ACME-Guest","accent"),(ax+60,ay+50,"eth0 · PoE ← Roseta A/01","up")]:
        w_=twidth(lab,11,SEG,600)+20; k.append(rect("Etiqueta enlace",lx,ly,w_,22,fill=t["elev"],stroke=t[c_],r=11)); k.append(text(lab,lx+10,ly+4,11,t[c_],600))
    k.append(toolrail(th,px+14,py+14,[(G["zin"],"Zoom +",False),(G["zout"],"Zoom −",False),(G["fit"],"Ajustar",False)]))
    c,kk=side_panel(th,X+W-380,Y+97,380,H2-97,"CONFIGURACIÓN DE DISPOSITIVO","AP01 · Access Point"); x0=X+W-360; fw=340; yy=Y+66+97
    kk.append(text("U6-Pro · 10.1.10.21 · 02:4E:4D:00:01:0A",x0,yy-4,11,t["text2"],family=MONO)); yy+=22
    def sec_head(lbl,yy,link=None):
        out=[text(lbl,x0,yy,14,t["text"],700)]; b=frame("Añadir · "+lbl,x0+fw-90,yy-4,90,26,stroke=t["border"],r=6,link=link); b["children"]+= [glyph(G["add"],x0+fw-80,yy+3,11,t["accent"]),text("Añadir",x0+fw-62,yy+1,12,t["accent"],600)]; out.append(b); return out
    kk+=sec_head("Puertos cableados",yy); yy+=30
    for (pn,desc,st,c_) in [("eth0 · 2.5GbE PoE+","Roseta A/01 → PP-01 p5 → SW-Core-01 p5 · VLAN 10 nativa / trunk 2,3,40","Completa","up"),("eth1 · 1GbE","Sin conectar","Puerto libre","free")]:
        cc=frame("Puerto cableado · "+pn,x0,yy,fw,72,fill=t["canvas"],stroke=t["border"],r=6); ck=cc["children"]
        ck+= [glyph(G["eth"],x0+12,yy+12,14,t["text2"]),text(pn,x0+34,yy+10,13,t["text"],700,MONO),text(desc,x0+12,yy+34,11,t["text2"],w=fw-24,lh=15)]
        pl,_=pill(st,x0+fw-twidth(st,11,SEG,600)-28,yy+9,t[c_],th); ck+=pl; kk.append(cc); yy+=80
    yy+=8; kk+=sec_head("Puertos inalámbricos",yy); yy+=30
    for (pn,band,ssid,vl,c_) in [("wlan0","5 GHz · canal 36 · 80 MHz","ACME-Corp","10 - Wi-Fi Corporativa","accent"),("wlan0","5 GHz · SSID adicional","ACME-Guest","3 - Guest VLAN","poe"),("wlan1","2.4 GHz · canal 6","ACME-IoT","2 - IoT VLAN","up")]:
        cc=frame(f"Puerto inalámbrico · {pn} · {ssid}",x0,yy,fw,78,fill=t["canvas"],stroke=t["border"],r=6); ck=cc["children"]
        ck+= [glyph(G["wifi"],x0+12,yy+12,14,t["text2"]),text(pn,x0+34,yy+10,13,t["text"],700,MONO),text(band,x0+90,yy+12,11,t["text2"])]
        cb=frame("ComboBox/SSID",x0+12,yy+38,170,30,stroke=t["border"],fill=t["surface"],r=4); cb["children"]+=[text(ssid,x0+22,yy+44,12,t["text"],600,MONO),glyph(G["chevd"],x0+160,yy+48,9,t["text2"])]; ck.append(cb)
        pl,_=pill(vl,x0+192,yy+43,t[c_],th); ck+=pl; kk.append(cc); yy+=86
    k.append(c)

# ------------------------------------------------------------------ RECURSOS
RTABS=["Locales","Pisos","Habitaciones","Dispositivos","Puertos","Conexiones"]
def res_head(th,X,Y,k,active):
    t=T[th]; cx=X+244
    k+=page_head(th,cx,Y+48,["Acme Industrial","HQ Madrid","Recursos",active],"Recursos")
    k+=tabs(th,cx,Y+108,RTABS,active,{"Dispositivos":S(th,"res_devices"),"Puertos":S(th,"res_ports"),"Conexiones":S(th,"res_ports"),"Locales":S(th,"loc_map")})
    k.append(rect("Divider",cx,Y+144,1172,1,fill=t["border"]))

def scr_res_devices(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172; res_head(th,X,Y,k,"Dispositivos")
    k.append(searchbox(th,cx,Y+158,280,None,"Buscar por ID, nombre o responsable"))
    xx=cx+292
    for lab,on in [("Local: Sede Central (HQ)",True),("Tipo: Todos",False),("Rack: Todos",False)]:
        f,w=chip(th,xx,Y+161,lab,on); k.append(f); xx+=w+8
    k.append(button(th,cx+cw-224,Y+158,"Columnas",glyph_ch=G["cols"],w=112)); k.append(button(th,cx+cw-104,Y+158,"Exportar",glyph_ch=G["export"],w=104))
    cols=[("ID",56),("Nombre",138),("Local",56),("Piso",42),("Habitación",112),("Rack / PatchPanel",126),("Tipo",88),("Puertos",62),("Conect.",62),("% Conectados",120),("Responsable",108),("Creado",84)]
    rows=[]; codes={"Router":"RT","Switch":"SW","PatchPanel":"PP"}; cnt={}
    for r in RACKS:
        for d in r["devices"]:
            n=len(d["ports"]); u=sum(p["state"]!="free" for p in d["ports"]); cnt[d["kind"]]=cnt.get(d["kind"],0)+1
            rows.append([dict(t=f"{codes[d['kind']]}{cnt[d['kind']]:02d}",k="mono",w=700),dict(t=d["name"],k="mono",w=700),"HQ" if r is R42 else "P1","P0" if r is R42 else "P1","CPD · MDF" if r is R42 else "Cuarto técnico",dict(t=r["name"],k="mono"),{"Router":"Router","Switch":"Switch","PatchPanel":"Patch Panel"}[d["kind"]],dict(t=str(n),k="mono"),dict(t=str(u),k="mono"),dict(k="bar",v=round(u*100/n)),"Laura Gómez" if r is R42 else "Iván Ruiz",dict(t="07/10/2026",k="mono")])
    for e in [e for e in ENDPOINTS if e["name"] in("AP-P1-SalaReuniones-03","CAM-Entrada-01","PRN-P0-Almacen-01")]:
        rows.append([dict(t={"AccessPoint":"AP03","IpCamera":"CAM01","Printer":"PRN01"}[e["kind"]],k="mono",w=700),dict(t=e["name"][:18],k="mono",w=700),"HQ",e["loc"].split(" - ")[0].replace("Planta ","P"),e["loc"].split(" - ")[1],dict(t="Roseta "+e["outlet"],k="mono"),KIND_LABEL[e["kind"]],dict(t="1",k="mono"),dict(t="1",k="mono"),dict(k="bar",v=100),e["at"],dict(t="07/10/2026",k="mono")])
    k.append(table(th,cx,Y+206,cw,cols,rows[:13],sel=1,rh=40,fs=12,name="DataGrid · Recursos › Dispositivos",pager=f"1–13 de {HQN+P1N} dispositivos",rowlinks={1:S(th,"res_ports"),0:S(th,"rack42")}))
from data import KIND_LABEL

def scr_res_ports(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172; res_head(th,X,Y,k,"Conexiones")
    xx=cx
    for lab in ["Local: Sede Central (HQ)","Habitación: CPD · MDF","Rack: RACK-CPD-01","Patch panel: PP-01"]:
        f,w=chip(th,xx,Y+161,lab,True); k.append(f); xx+=w+8
    k.append(button(th,cx+cw-104,Y+158,"Exportar",glyph_ch=G["export"],w=104))
    # árbol
    tr=card2(th,"Árbol · Local / Habitación / Rack / Patch panel",cx,Y+206,280,H2-206-24,"Ubicación"); kk=tr["children"]
    nodes=[(0,"Sede Central (HQ)","Pin",False),(1,"P0 · Planta baja",None,False),(2,"CPD · MDF",None,False),(3,"RACK-CPD-01","Rack",False),(4,"SW-Core-01 · 52 puertos","Switch",False),(4,"PP-01 · 24 puertos","PatchPanel",True),(4,"PP-02 · 24 puertos","PatchPanel",False),(4,"PP-03 · 48 puertos","PatchPanel",False),(2,"Recepción · 6 rosetas",None,False),(0,"Planta 1 / Producción (P1)","Pin",False),(3,"RACK-P1-01","Rack",False)]
    for i,(lv,lab,ic,sel) in enumerate(nodes):
        yy=Y+246+i*32; x=cx+12+lv*16
        f=frame("Nodo árbol · "+lab+(" (seleccionado)" if sel else ""),cx+8,yy,264,28,fill=t["accent"] if sel else None,fop=0.14 if sel else None,r=4,link=S(th,"rack42") if lab=="RACK-CPD-01" else None)
        f["children"].append(glyph(G["chevd"] if lv<4 else "",x,yy+9,9,t["text2"]))
        if ic: f["children"].append(devicon(ic,x+14,yy+6,16,t["accent"] if sel else t["text2"]))
        f["children"].append(text(lab,x+(36 if ic else 16),yy+5,12,t["text"],600 if sel else 400,MONO if "-" in lab and "Planta" not in lab else SEG)); kk.append(f)
    k.append(tr)
    # tabla conexiones PP-01
    cols=[("Origen",150),("Patch panel",104),("Roseta",84),("Destino",168),("Estado",130),("VLAN",64),("Velocidad",96)]
    rows=[]
    for n in list(range(1,13))+[24]:
        tr_=resolve("PP-01",n); h=tr_["hops"]; lab,ck=STATUS[tr_["c"]]
        org=h[0]["title"].replace(" · Puerto "," · p"); pp=f"PP-01 · p{n}"
        ro=next((x["title"].replace("Roseta ","") for x in h if x["kind"]=="WallOutlet"),"—"); de=next((x["title"] for x in h if x["kind"]=="Endpoint"),"—")
        det=h[0].get("det",[]); vl=next((d.replace("VLAN ","") for d in det if d.startswith("VLAN")),"—"); sp=(det[0] if det else "—")+(" · PoE" if "PoE" in det else "")
        rows.append([dict(t=org,k="link",mono=True,link=S(th,"rack42sel")),dict(t=pp,k="mono"),dict(t=ro,k="mono"),dict(t=de,k="mono"),dict(t=lab,k="pill",c=ck),dict(t=vl,k="mono"),dict(t=sp,k="mono")])
    k.append(table(th,cx+296,Y+206,cw-296,cols,rows,hov=0,rh=40,fs=12,name="DataGrid · Conexiones (origen → patch panel → destino)",pager="PP-01 · 24 puertos · 21 completas · 1 sin roseta"))

# ------------------------------------------------------------------ ACTIVIDAD
def scr_activity(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","HQ Madrid","Actividad / Logs"],"Actividad / Logs","Auditoría de cambios")
    k.append(button(th,cx+cw-110,Y+76,"Exportar",glyph_ch=G["export"],w=110))
    fb=card2(th,"Barra de filtros",cx,Y+124,cw,112); kk=fb["children"]
    fk,_=field(th,cx+16,Y+136,150,"Fecha desde","01/11/2026",kind="date"); kk+=fk; fk,_=field(th,cx+178,Y+136,150,"Fecha hasta","28/11/2026",kind="date"); kk+=fk
    fk,_=field(th,cx+340,Y+136,190,"Recurso","Todos",kind="combo"); kk+=fk; fk,_=field(th,cx+542,Y+136,190,"Usuario","Todos",kind="combo"); kk+=fk
    kk.append(text("Acción",cx+750,Y+136,12,t["text"],600)); xx=cx+750
    for lab,on in [("Crear",True),("Editar",True),("Parchear",True),("Eliminar",False),("Importar",False)]:
        f,w=chip(th,xx,Y+157,lab,on,h=24); kk.append(f); xx+=w+6
    kk.append(text("Tipo de recurso",cx+16,Y+204,12,t["text"],600)); xx=cx+130
    for lab,on in [("Dispositivo",True),("Rack",True),("VLAN",True),("WLAN",False),("Usuario",False),("Local",False)]:
        f,w=chip(th,xx,Y+200,lab,on,h=24); kk.append(f); xx+=w+6
    k.append(fb)
    AC={"Crear":"up","Editar":"accent","Parchear":"poe","Eliminar":"down","Importar":"text2"}
    logs=[("28/11/2026 09:42","Parchear","Dispositivo","SW-Core-01 · p14","rack42sel","Laura Gómez","Latiguillo PP-01 p14 → SW-Core-01 p14 (VLAN 20)"),
          ("28/11/2026 09:15","Editar","Rack","RACK-CPD-01","rack_editor","Laura Gómez","Reglas: añadido aviso «Consultar antes de parchear»"),
          ("27/11/2026 18:03","Crear","VLAN","VLAN 30 · Cámaras CCTV","net_vlan","Iván Ruiz","Subred 10.1.30.0/24 · DHCP activo"),
          ("27/11/2026 17:20","Editar","Dispositivo","AP01","net_assign","Iván Ruiz","wlan0: añadido SSID ACME-Guest (VLAN 3)"),
          ("27/11/2026 12:48","Parchear","Dispositivo","PP-02 · p5","rack42","Hugo Medina","Latiguillo retirado (traza: Sin latiguillo)"),
          ("26/11/2026 16:05","Crear","Dispositivo","CAM02","loc_floor","Hugo Medina","Colocada en Almacén · P0"),
          ("26/11/2026 10:31","Editar","VLAN","VLAN 2 · IoT VLAN","net_vlan","Laura Gómez","Gateway 10.2.0.1 → 10.2.0.254"),
          ("25/11/2026 19:12","Crear","Rack","RACK-P1-01","rack24","Iván Ruiz","24U · Cuarto técnico P1"),
          ("25/11/2026 09:00","Editar","Dispositivo","SW-Core-02 · p47–48","rack42","Sara Benítez","Puertos deshabilitados (mantenimiento)"),
          ("24/11/2026 13:44","Parchear","Dispositivo","SW-P1-01 · p25","rack24sel","Iván Ruiz","Uplink SFP+ → RT-P1-01 p9 (10GbE)")]
    cols=[("Fecha y hora",150),("Acción",100),("Tipo de recurso",130),("Recurso",210),("Usuario",140),("Detalle del cambio",400)]
    rows=[[dict(t=a,k="mono"),dict(t=b,k="pill",c=AC[b]),c,dict(t=d,k="link",mono=True,link=S(th,e)),f,dict(t=g,c="text2")] for a,b,c,d,e,f,g in logs]
    k.append(table(th,cx,Y+252,cw,cols,rows,hov=0,rh=44,name="DataGrid · Auditoría",pager="1–10 de 214 eventos"))

# ------------------------------------------------------------------ LIBRERÍA
LIB=[("Switch 48 PoE + 4 SFP+","Ubiquiti","USW-Pro-48-PoE","Switch","1",[("PoE+","poe"),("10G","accent")]),("Switch 48 + 4 SFP+","Ubiquiti","USW-Pro-48","Switch","1",[("10G","accent")]),
     ("Switch 24 PoE + 2 SFP+","Ubiquiti","USW-Pro-24-PoE","Switch","1",[("PoE+","poe")]),("Router 8 RJ45 + 2 SFP+","Ubiquiti","UDM-Pro","Router","1",[("WAN","text2"),("10G","accent")]),
     ("Patch Panel Cat6 24p","Panduit","CP24BLY","Patch Panel","1",[("Cat6","up")]),("Patch Panel Cat6 48p 2U","Panduit","CP48BLY","Patch Panel","2",[("Cat6","up")]),
     ("Firewall perimetral","Fortinet","FortiGate 100F","Firewall","1",[("HA","down")]),("Servidor de virtualización","Dell","PowerEdge R650","Servidor","1",[("iDRAC","text2")]),
     ("UPS 3000VA","APC","SMT3000RMI2U","UPS","2",[("SAI A","poe")]),("Bandeja Rack 1U","Genérico","TRAY-1U-450","Bandeja Rack","1",[]),("Cable Manager 1U","Panduit","NCMHAF1","Cable Manager","1",[])]
def scr_lib(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","Librería de dispositivos"],"Librería de dispositivos","11 modelos")
    k+=tabs(th,cx,Y+108,["Dispositivos de Rack","Tipos de dispositivo"],"Dispositivos de Rack"); k.append(rect("Divider",cx,Y+144,cw,1,fill=t["border"]))
    k.append(searchbox(th,cx,Y+160,320,None,"Buscar por nombre, marca o modelo"))
    k.append(button(th,cx+cw-110,Y+160,"Crear",primary=True,glyph_ch=G["add"],link=S(th,"lib_modal"),w=110))
    cols=[("Nombre",270),("Marca",130),("Modelo",180),("Tipo",140),("U",60),("Etiquetas",240),("Acciones",120)]
    rows=[[dict(t=n,k="b"),m,dict(t=mo,k="mono"),tp,dict(t=u,k="mono"),dict(k="pills",items=tg),dict(k="act",items=[(G["edit"],S(th,"lib_modal"),"Editar"),(G["copy"],None,"Duplicar"),(G["dele"],None,"Eliminar")])] for n,m,mo,tp,u,tg in LIB]
    k.append(table(th,cx,Y+208,cw,cols,rows,hov=0,rh=44,name="DataGrid · Librería de dispositivos",pager="1–11 de 11",rowlinks={0:S(th,"lib_modal")}))

PTYPES=["Copper / RJ45","Fiber","SFP","USB-A","USB-C","HDMI","DP","VGA","PS/2","Audio"]
def scr_lib_modal(th,X,Y,k):
    t=T[th]; scr_lib(th,X,Y,k)
    mk,d=modal(th,X,Y,H2,1240,820,"Editor de dispositivos","Switch 48 PoE + 4 SFP+ · plantilla de la librería",close_link=S(th,"lib")); dx,dy=d["absoluteBoundingBox"]["x"],d["absoluteBoundingBox"]["y"]; kk=d["children"]
    x0=dx+24; fw=380; yy=dy+84
    fk,hh=field(th,x0,yy,fw,"Nombre","Switch 48 PoE + 4 SFP+",True); kk+=fk; yy+=hh-6
    fk,_=field(th,x0,yy,185,"Marca","Ubiquiti"); kk+=fk; fk,_=field(th,x0+195,yy,185,"Modelo","USW-Pro-48-PoE",mono=True); kk+=fk; yy+=hh-6
    fk,_=field(th,x0,yy,270,"Tipo de dispositivo","Switch",True,kind="combo"); kk+=fk; fk,_=field(th,x0+280,yy,100,"Unidades U","1",mono=True); kk+=fk; yy+=hh-6
    fk,_=field(th,x0,yy,185,"MAC","74:83:C2:1A:0F:00",mono=True); kk+=fk; fk,_=field(th,x0+195,yy,185,"IP","10.1.99.11",mono=True); kk+=fk; yy+=hh-6
    fk,h2=field(th,x0,yy,fw,"Especificaciones","48× 1GbE PoE+ (802.3at), 4× SFP+ 10G, 600 W PoE, 1U, gestión L3",kind="multi",h=56); kk+=fk; yy+=h2-6
    fk,h2=field(th,x0,yy,fw,"Notas","Plantilla validada para CPD HQ.",kind="multi",h=48); kk+=fk; yy+=h2-6
    kk.append(text("Etiquetas",x0,yy,12,t["text"],600)); xx=x0
    for lab,c_ in [("PoE+","poe"),("10G","accent"),("Core","up")]:
        bl,bw=badge(th,xx,yy+22,lab+"  ×",t[c_]); kk+=bl; xx+=bw+6
    kk.append(text("+ Añadir etiqueta",xx+4,yy+24,12,t["accent"],600))
    # editor visual de puertos
    ex=dx+430; ew=1240-430-24; ey=dy+84
    kk.append(rect("Divider vertical",ex-14,ey,1,820-84-84,fill=t["border"]))
    kk.append(text("Distribución de puertos",ex,ey,14,t["text"],700))
    sk,_=seg(th,ex+ew-210,ey-6,["Frontal","Trasero"],"Frontal",name="Conmutador Frontal / Trasero"); kk+=sk
    kk.append(text("Arrastra un tipo de puerto o elemento a la rejilla del chasis.",ex,ey+24,12,t["text2"]))
    xx=ex; yy=ey+52
    for i,pt in enumerate(PTYPES):
        f,w=chip(th,xx,yy,pt,i==0,h=28,glyph_ch=G["eth"] if i<3 else "" if "USB" in pt else "" if pt in("HDMI","DP","VGA") else "" if pt=="PS/2" else "")
        if xx+w>ex+ew: xx=ex; yy+=36; f,w=chip(th,xx,yy,pt,i==0,h=28,glyph_ch=G["eth"] if i<3 else "" if "USB" in pt else "" if pt in("HDMI","DP","VGA") else "" if pt=="PS/2" else "")
        kk.append(f); xx+=w+6
    kk.append(rect("Separador tipos",xx+2,yy+4,1,20,fill=t["border"])); xx+=10
    for lab,g_ in [("Texto",G["text"]),("Icono",G["emoji"])]:
        f,w=chip(th,xx,yy,lab,False,h=28,glyph_ch=g_); kk.append(f); xx+=w+6
    gy=yy+52; gw=ew; gh=230
    grid=frame("Rejilla del chasis (1U · frontal)",ex,gy,gw,gh,fill=t["face"],stroke=t["border"],r=6); gk=grid["children"]
    cs=16; cols_=int((gw-40)/cs); rows_=int((gh-40)/cs)
    for c_ in range(cols_+1): gk.append(rect("Guía",ex+20+c_*cs,gy+20,1,rows_*cs,fill=t["border"],fop=0.5))
    for r_ in range(rows_+1): gk.append(rect("Guía",ex+20,gy+20+r_*cs,cols_*cs,1,fill=t["border"],fop=0.5))
    gk.append(text("Ubiquiti USW-Pro-48-PoE",ex+28,gy+28,11,t["text2"],700,MONO))
    for n in range(48):
        c_=n//2; r_=n%2; bx=ex+20+(6+c_*2+(c_//6))*cs/1.0*0.5+60; by=gy+70+r_*24
        bx=ex+80+c_*24+(c_//6)*6
        gk.append(rect(f"Puerto RJ45 {n+1}",bx,by,22,18,fill=t["up"] if n<30 else t["hole"],stroke=None if n<30 else t["free"],r=3))
        if n<30 and n%3==0: gk.append(rect("PoE",bx,by+15,22,3,fill=t["poe"],r=1))
    for j in range(4): gk.append(rect(f"SFP+ {49+j}",ex+80+594+16+(j%2)*36,gy+68+(j//2)*26,30,22,fill=t["hole"],stroke=t["accent"],r=3))
    gk.append(text("1",ex+80,gy+118,9,t["text2"],family=MONO)); gk.append(text("47 / 48",ex+80+23*24+18-10,gy+118,9,t["text2"],family=MONO)); gk.append(text("SFP+ 49–52",ex+80+594+16,gy+124,9,t["text2"],600))
    # puerto arrastrándose
    gx_,gy_=ex+gw-150,gy+160
    gk.append(rect("Puerto arrastrado (fantasma)",gx_,gy_,22,18,fill=t["accent"],fop=0.35,stroke=t["accent"],sw=2,dash=[3,2],r=3)); gk.append(text("Copper / RJ45",gx_+30,gy_+2,11,t["accent"],600))
    gk.append(glyph("",gx_+14,gy_+14,16,t["text"],"Cursor arrastrar"))
    gk.append(text("Texto: «MGMT»",ex+28,gy+180,11,t["text"],700,MONO))
    kk.append(grid)
    py_=gy+gh+16
    pr=card2(th,"Propiedades del puerto seleccionado",ex,py_,gw,130,"Puerto 14 · Copper / RJ45",fill=t["canvas"]); pk=pr["children"]
    for j,(lab,val,kind) in enumerate([("Etiqueta","14",None),("Velocidad","1 GbE",'combo'),("PoE","802.3at (PoE+)","combo"),("VLAN por defecto","20 - Usuarios","combo")]):
        fk,_=field(th,ex+16+j*((gw-32)/4),py_+44,(gw-32)/4-12,lab,val,kind=kind); pk+=fk
    kk.append(pr)
    kk.append(button(th,dx+1240-24-280,dy+820-52,"Cancelar",link=S(th,"lib"),w=130)); kk.append(button(th,dx+1240-24-140,dy+820-52,"Guardar",primary=True,glyph_ch=G["save"],link=S(th,"lib"),w=140))
    k+=mk

# ------------------------------------------------------------------ PROYECTOS
PROJ=[("HQ Madrid — Sede Central","Acme Industrial",3,2,HQN+P1N,9,5,"Laura Gómez",("Activo","up")),("Planta Producción P1","Acme Industrial",1,1,P1N,3,2,"Iván Ruiz",("Activo","up")),
      ("Retail — Tiendas Norte","Acme Retail",6,6,212,4,3,"Hugo Medina",("Activo","up")),("Migración CPD 2027","Acme Industrial",1,0,0,2,0,"Sara Benítez",("Borrador","text2"))]
def scr_projects(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","Proyectos"],"Proyectos","4 proyectos")
    k.append(searchbox(th,cx,Y+120,300,None,"Buscar proyecto"))
    k.append(button(th,cx+cw-380-170,Y+120,"Crear proyecto",primary=True,glyph_ch=G["add"],w=160))
    gw=cw-380-16; cwid=(gw-16)/2
    for i,(n,org,lo,ra,de,la,wl,resp,st) in enumerate(PROJ):
        x=cx+(i%2)*(cwid+16); y=Y+168+(i//2)*262
        c=frame(f"Tarjeta de proyecto · {n}"+(" (PointerOver)" if i==0 else ""),x,y,cwid,246,fill=t["hover"] if i==0 else t["surface"],stroke=t["accent"] if i==0 else t["border"],r=8,link=S(th,"project_detail") if i<2 else None); kk=c["children"]
        kk.append(rect("IconTile",x+16,y+16,40,40,fill=t["accent"],fop=0.14,r=6)); kk.append(glyph(G["folder"],x+27,y+28,18,t["accent"]))
        kk.append(text(n,x+68,y+16,15,t["text"],700)); kk.append(text(org,x+68,y+38,12,t["text2"]))
        pl,_=pill(st[0],x+cwid-twidth(st[0],11,SEG,600)-32,y+18,t[st[1]],th); kk+=pl
        for j,(lab,v) in enumerate([("Locales",lo),("Racks",ra),("Dispositivos",de),("LAN / VLAN",la),("Wi-Fi WLAN",wl)]):
            bx=x+16+j*(cwid-32)/5; kk.append(text(str(v),bx,y+80,20,t["text"],700,MONO)); kk.append(text(lab,bx,y+108,11,t["text2"]))
        kk.append(rect("Divider",x+16,y+140,cwid-32,1,fill=t["border"]))
        kk.append(ellipse("Avatar",x+16,y+156,24,24,fill=t["accent"])); kk.append(text("".join(w[0] for w in resp.split()),x+16,y+161,10,t["on"],700,w=24,align="CENTER"))
        kk.append(text("Responsable · "+resp,x+48,y+160,12,t["text"])); kk.append(text("Actualizado 2"+str(7-i)+"/11/2026",x+16,y+200,11,t["text2"]))
        kk.append(button(th,x+cwid-130,y+194,"Abrir",glyph_ch=G["openw"],link=S(th,"project_detail") if i<2 else None,w=114))
        k.append(c)
    # panel crear
    px=cx+cw-380; c=card2(th,"Panel · Crear proyecto",px,Y+120,380,H2-120-24,"Nuevo proyecto"); kk=c["children"]; x0=px+16; fw=348; yy=Y+160
    for lab,val,req,kind in [("Nombre del proyecto","",True,None),("Organización","Acme Industrial S.L.",True,"combo"),("Responsable","Laura Gómez",False,"combo")]:
        fk,hh=field(th,x0,yy,fw,lab,val,req,ph="p. ej. Clínica Sur — CPD" if not val else None,kind=kind,focus=lab.startswith("Nombre")); kk+=fk; yy+=hh-4
    kk.append(text("Vincular al crear",x0,yy,12,t["text"],600)); yy+=24
    for lab,on in [("Locales existentes (3)",True),("Racks (2)",True),("Dispositivos de la librería",False),("Redes LAN / VLAN (9)",True),("Wi-Fis WLAN (5)",False)]:
        kk+=checkbox(th,x0,yy,lab,on); yy+=30
    fk,hh=field(th,x0,yy,fw,"Descripción","",ph="Alcance, sedes y notas",kind="multi",h=60); kk+=fk; yy+=hh
    kk.append(button(th,x0,Y+H2-24-52,"Crear proyecto",primary=True,glyph_ch=G["add"],link=S(th,"project_detail"),w=fw))
    k.append(c)

def scr_project_detail(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","Proyectos","HQ Madrid — Sede Central"],"HQ Madrid — Sede Central",None,{"Proyectos":S(th,"projects")})
    pl,_=pill("Activo",cx+twidth("HQ Madrid — Sede Central",22,SEG,600)+16,Y+80,t["up"],th); k+=pl
    k.append(button(th,cx+cw-240,Y+76,"Exportar",glyph_ch=G["export"],link=S(th,"settings_io"),w=110)); k.append(button(th,cx+cw-120,Y+76,"Editar",primary=True,glyph_ch=G["edit"],w=120))
    tiles=[("Locales","3","loc_map","Pin"),("Racks","2","racks","Rack"),("Dispositivos",str(HQN+P1N),"res_devices","Devices"),("LAN / VLAN","9","net_vlan",G["topo"]),("Wi-Fi WLAN","5","net_wlan",G["wifi"]),("Usuarios","6","users",G["people"])]
    tw_=(cw-5*12)/6
    for i,(lab,v,dest,ic) in enumerate(tiles):
        x=cx+i*(tw_+12); c=frame(f"Resumen · {lab}",x,Y+124,tw_,92,fill=t["surface"],stroke=t["border"],r=8,link=S(th,dest)); kk=c["children"]
        kk.append(devicon(ic,x+16,Y+140,18,t["accent"]) if ic in ICONS or ic in DEVGLYPH else glyph(ic,x+16,Y+141,16,t["accent"]))
        kk.append(text(v,x+16,Y+164,24,t["text"],700,MONO)); kk.append(text(lab,x+tw_-16-twidth(lab,12),Y+142,12,t["text2"])); k.append(c)
    lw=(cw-16)/2; y0=Y+232
    def listcard(x,y,w,h,title,items,dest,addlab):
        c=card2(th,"Vinculados · "+title,x,y,w,h,title); kk=c["children"]
        b=frame("Vincular · "+title,x+w-118,y+10,102,28,stroke=t["border"],r=6); b["children"]+=[glyph(G["link"],x+w-108,y+18,11,t["accent"]),text(addlab,x+w-90,y+15,12,t["accent"],600)]; kk.append(b)
        for j,(a,b_,c_) in enumerate(items):
            yy=y+48+j*40; r_=frame("Elemento · "+a,x+8,yy,w-16,36,r=4,link=S(th,dest[j] if isinstance(dest,list) else dest))
            r_["children"]+=[text(a,x+20,yy+9,13,t["text"],700,MONO if any(ch.isdigit() for ch in a) else SEG),text(b_,x+w/2-20,yy+10,12,t["text2"])]
            if c_: pl,_=pill(c_[0],x+w-twidth(c_[0],11,SEG,600)-36,yy+8,t[c_[1]],th); r_["children"]+=pl
            kk.append(r_)
        return c
    k.append(listcard(cx,y0,lw,178,"Racks",[("RACK-CPD-01","42U · CPD · 77% ocupación",("Operativo","up")),("RACK-P1-01","24U · Cuarto técnico P1 · 63%",("Operativo","up")),("+ Abrir Editor de Rack","Front / Back · PortTraceTooltip",None)],["rack42","rack24","rack_editor"],"Vincular"))
    k.append(listcard(cx+lw+16,y0,lw,178,"Locales",[(L["name"],L["addr"][:34],(L["st"][0][:10],L["st"][1])) for L in LOCALES],"loc_map","Vincular"))
    k.append(listcard(cx,y0+194,lw,218,"Redes LAN / VLAN",[(f"VLAN {v[2]} · {v[0]}",v[3],None) for v in VLANS[2:6]],"net_vlan","Vincular"))
    k.append(listcard(cx+lw+16,y0+194,lw,218,"Wi-Fis WLAN",[(w_[0],w_[1],None) for w_ in WLANS[:4]],"net_wlan","Vincular"))
    qa=card2(th,"Accesos rápidos",cx,y0+428,cw,96,"Accesos rápidos"); kk=qa["children"]; xx=cx+16
    for lab,g_,dest in [("Mapa de locales",G["map"],"loc_map"),("Plano de planta",G["map"],"loc_floor"),("Editor de Rack",G["edit"],"rack_editor"),("Recursos",G["cols"],"res_devices"),("Actividad",G["clock"],"activity"),("Usuarios del proyecto",G["people"],"users")]:
        b=button(th,xx,y0+474,lab,glyph_ch=g_,link=S(th,dest)); kk.append(b); xx+=b["absoluteBoundingBox"]["width"]+10
    k.append(qa)

# ------------------------------------------------------------------ USUARIOS
USERS=[("laura.gomez@acme-industrial.es","Laura Gómez","Administrador","Acceso total"),("ivan.ruiz@acme-industrial.es","Iván Ruiz","Administrador","Acceso total"),
       ("hugo.medina@acme-industrial.es","Hugo Medina","Lector","Escritura: HQ Madrid · Lectura: P1"),("sara.benitez@acme-industrial.es","Sara Benítez","Lector","Lectura: HQ Madrid, Migración CPD"),
       ("soporte@partner-it.es","Equipo Partner IT","Lector","Lectura: Retail — Tiendas Norte"),("nuria.pena@acme-industrial.es","Nuria Peña","Lector","Lectura: Acme Industrial (org.)")]
def scr_users(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","Usuarios y permisos"],"Usuarios y permisos","6 usuarios")
    k.append(searchbox(th,cx,Y+120,320,None,"Buscar por email o nombre"))
    k.append(button(th,cx+cw-170,Y+120,"Añadir usuario",primary=True,glyph_ch=G["add"],link=S(th,"users_modal"),w=170))
    cols=[("Email",270),("Nombre",150),("Rol",130),("Permisos",280),("Creado",110),("Actualizado",110),("Acciones",100)]
    rows=[[dict(t=e,k="mono"),dict(t=n,k="b"),dict(t=r,k="pill",c="accent" if r=="Administrador" else "text2"),dict(t=p,c="text2"),dict(t="07/10/2026",k="mono"),dict(t=f"2{i}/11/2026",k="mono"),dict(k="act",items=[(G["edit"],S(th,"users_modal"),"Editar"),(G["dele"],None,"Eliminar")])] for i,(e,n,r,p) in enumerate(USERS)]
    k.append(table(th,cx,Y+168,cw,cols,rows,hov=2,rh=48,name="DataGrid · Usuarios",pager="1–6 de 6 usuarios",rowlinks={2:S(th,"users_modal")}))

def scr_users_modal(th,X,Y,k):
    t=T[th]; scr_users(th,X,Y,k)
    mk,d=modal(th,X,Y,H2,680,720,"Añadir usuario","Se enviará una invitación por email.",close_link=S(th,"users")); dx,dy=d["absoluteBoundingBox"]["x"],d["absoluteBoundingBox"]["y"]; kk=d["children"]
    x0=dx+24; fw=632; yy=dy+80
    fk,hh=field(th,x0,yy,fw,"Email","marta.sanchez@acme-industrial.es",True,mono=True,focus=True); kk+=fk; yy+=hh-6
    fk,_=field(th,x0,yy,200,"Nombre","Marta",True); kk+=fk; fk,_=field(th,x0+212,yy,240,"Apellidos","Sánchez Ortega",True); kk+=fk; fk,_=field(th,x0+464,yy,168,"Teléfono","+34 600 123 456",mono=True); kk+=fk; yy+=hh
    kk.append(text("Permisos",x0,yy,15,t["text"],700)); yy+=28
    for j,(lab,sub,on) in enumerate([("Acceso total (Administrador)","Gestiona todo: proyectos, usuarios, pagos.",False),("Acceso restringido (Lector / Personalizado)","Elige lectura y escritura por proyecto u organización.",True)]):
        bx=x0+j*322; b=frame("Opción permisos · "+lab,bx,yy,310,66,fill=t["accent"] if on else None,fop=0.10 if on else None,stroke=t["accent"] if on else t["border"],sw=2 if on else 1,r=6); b["children"]+=radio(th,bx+12,yy+12,"",on)
        b["children"]+=[text(lab,bx+40,yy+10,13,t["text"],600,w=260),text(sub,bx+40,yy+30,11,t["text2"],w=260)]; kk.append(b)
    yy+=82
    kk.append(searchbox(th,x0,yy,fw,None,"Buscar proyecto u organización")); yy+=44
    lc=frame("Lista de permisos (lectura / escritura)",x0,yy,fw,268,stroke=t["border"],r=6); lk=lc["children"]
    lk.append(rect("Cabecera",x0+1,yy+1,fw-2,32,fill=t["hover"],fop=0.6)); lk+= [text("Proyecto / Organización",x0+14,yy+9,12,t["text2"],600),text("Permisos de lectura",x0+fw-280,yy+9,12,t["text2"],600),text("Permisos de escritura",x0+fw-140,yy+9,12,t["text2"],600)]
    for j,(lab,org,rd,wr) in enumerate([("Acme Industrial S.L.","Organización",False,False),("HQ Madrid — Sede Central","Proyecto",True,True),("Planta Producción P1","Proyecto",True,False),("Retail — Tiendas Norte","Proyecto",False,False),("Migración CPD 2027","Proyecto",True,False)]):
        ry=yy+36+j*46; lk+= [devicon("Pin" if org=="Proyecto" else G["home"],x0+14,ry+14,16,t["text2"]) ,text(lab,x0+40,ry+6,13,t["text"],600),text(org,x0+40,ry+24,11,t["text2"])]
        lk+=checkbox(th,x0+fw-280+50,ry+14,None,rd); lk+=checkbox(th,x0+fw-140+50,ry+14,None,wr)
        lk.append(rect("Divider",x0+8,ry+45,fw-16,1,fill=t["border"],fop=0.6))
    kk.append(lc)
    kk.append(button(th,dx+680-24-300,dy+720-52,"Cancelar",link=S(th,"users"),w=120)); kk.append(button(th,dx+680-24-170,dy+720-52,"Añadir usuario",primary=True,glyph_ch=G["add"],link=S(th,"users"),w=170))
    k+=mk

# ------------------------------------------------------------------ CONFIGURACIÓN
STABS=["Apariencia","Importar y Exportar","Cuenta"]
def scr_settings(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","Configuración"],"Configuración")
    k+=tabs(th,cx,Y+100,STABS,"Apariencia",{"Importar y Exportar":S(th,"settings_io")}); k.append(rect("Divider",cx,Y+136,cw,1,fill=t["border"]))
    c=card2(th,"Apariencia · Tema",cx,Y+156,cw,240,"Tema de la aplicación"); kk=c["children"]
    kk.append(text("Cambia entre el tema Claro y Oscuro (tokens UniFiTheme.xaml). El enlace lleva a la misma pantalla en el otro tema.",cx+16,Y+192,12,t["text2"]))
    for j,(lab,mode) in enumerate([("Claro","light"),("Oscuro","dark"),("Usar tema del sistema",None)]):
        on=mode==th; bx=cx+16+j*280; T2=T[mode or th]; Yb=Y
        b=frame(f"Opción tema · {lab}"+(" (seleccionado)" if on else ""),bx,Y+210,264,170,stroke=t["accent"] if on else t["border"],sw=2 if on else 1,r=8,link=SID[(mode,"settings")] if mode and mode!=th else None); bk=b["children"]
        if mode:
            bk+= [rect("Miniatura",bx+12,Y+222,240,110,fill=T2["canvas"],stroke=T2["border"],r=6),rect("Mini sidebar",bx+12,Y+222,56,110,fill=T2["canvas"],stroke=T2["border"],r=6),
                  rect("Mini item",bx+20,Y+236,40,8,fill=T2["accent"],r=2),rect("Mini item",bx+20,Y+252,40,6,fill=T2["text2"],r=2),rect("Mini item",bx+20,Y+264,40,6,fill=T2["text2"],r=2),
                  rect("Mini card",bx+78,Y+234,164,40,fill=T2["surface"],stroke=T2["border"],r=4),rect("Mini card",bx+78,Y+282,164,40,fill=T2["surface"],stroke=T2["border"],r=4),rect("Mini puertos",bx+88,Y+248,60,8,fill=T2["up"],r=2)]
        else:
            bk+= [rect("Miniatura claro",bx+12,Y+222,120,110,fill=T["light"]["canvas"],r=6),rect("Miniatura oscuro",bx+132,Y+222,120,110,fill=T["dark"]["canvas"],r=6)]
        bk+=radio(th,bx+12,Y+346,lab,on)
        k.append(b) if False else kk.append(b)
    k.append(c)
    c=card2(th,"API de mapa libre",cx,Y+412,cw,H2-412-24,"API de mapa libre (Locales)"); kk=c["children"]
    kk.append(text("Solo proveedores libres: OpenStreetMap (raster) o MapLibre GL (vector). Mapbox no está soportado (licencia y token propietario).",cx+16,Y+446,12,t["text2"]))
    yy=Y+476; kk+=radio(th,cx+16,yy,"MapLibre GL · estilo vectorial",True); kk+=radio(th,cx+300,yy,"OpenStreetMap · teselas raster",False); yy+=36
    fk,hh=field(th,cx+16,yy,640,"URL de teselas (raster)","https://tile.openstreetmap.org/{z}/{x}/{y}.png",mono=True); kk+=fk; yy+=hh-4
    fk,_=field(th,cx+16,yy,640,"URL de estilo MapLibre","https://demotiles.maplibre.org/style.json",mono=True); kk+=fk; yy+=hh-4
    fk,_=field(th,cx+16,yy,400,"Atribución","© OpenStreetMap contributors"); kk+=fk
    fk,_=field(th,cx+428,yy,228,"Centro por defecto","40.4203, -3.6880 · z13",mono=True); kk+=fk
    kk.append(osm_map(th,cx+690,Y+476,cw-706,H2-476-44,[("Sede Central (HQ)",0.47,0.5,True,1)],name="Vista previa · MapLibre GL + OSM"))
    k.append(c)

def scr_settings_io(th,X,Y,k):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","Configuración","Importar y Exportar"],"Configuración")
    k+=tabs(th,cx,Y+100,STABS,"Importar y Exportar",{"Apariencia":S(th,"settings")}); k.append(rect("Divider",cx,Y+136,cw,1,fill=t["border"]))
    hw=(cw-16)/2
    c=card2(th,"Exportar",cx,Y+156,hw,H2-156-24,"Exportar"); kk=c["children"]; x0=cx+16; yy=Y+186
    kk.append(text("Selecciona qué exportar del proyecto «HQ Madrid — Sede Central».",x0,yy,12,t["text2"])); yy+=30
    for lab,sub,on in [("Organizaciones","Acme Industrial S.L. · Acme Retail",True),("Proyectos","4 proyectos con sus vínculos",True),("Equipos","Inventario (racks, dispositivos, puertos) y librería de dispositivos",True),("Mapas / Planos creados","Planos de planta (PNG/WEBP) + habitaciones y posiciones",False)]:
        b=frame("Opción exportar · "+lab,x0,yy,hw-32,60,stroke=t["border"],r=6,fill=t["canvas"]); b["children"]+=checkbox(th,x0+14,yy+20,None,on); b["children"]+=[text(lab,x0+46,yy+10,13,t["text"],600),text(sub,x0+46,yy+30,11,t["text2"])]; kk.append(b); yy+=70
    kk.append(text("Formato",x0,yy+4,12,t["text"],600)); sk,_=seg(th,x0,yy+24,["JSON","ZIP","CSV"],"ZIP"); kk+=sk
    kk.append(text("ZIP = JSON + planos + fotos · CSV = solo tablas",x0+170,yy+31,11,t["text2"])); yy+=80
    kk.append(button(th,x0,yy,"Exportar selección",primary=True,glyph_ch=G["export"],w=200))
    kk.append(text("Última exportación: 21/11/2026 · rackpulse-hq-2026-11-21.zip",x0,yy+48,11,t["text2"]))
    k.append(c)
    ix=cx+hw+16; c=card2(th,"Importar",ix,Y+156,hw,H2-156-24,"Importar"); kk=c["children"]; x0=ix+16; yy=Y+186
    kk.append(text("Importa organizaciones, proyectos, equipos y planos (JSON / ZIP / CSV).",x0,yy,12,t["text2"])); yy+=30
    dz=frame("Zona drag-and-drop de importación",x0,yy,hw-32,130,fill=t["accent"],fop=0.06,stroke=t["accent"],dash=[6,4],r=8)
    dz["children"]+=[glyph(G["imp"],x0+(hw-32)/2-14,yy+24,28,t["accent"]),text("Arrastra aquí un archivo .json, .zip o .csv",x0,yy+66,14,t["text"],600,w=hw-32,align="CENTER"),text("o haz clic para seleccionarlo · máx. 200 MB",x0,yy+90,12,t["text2"],w=hw-32,align="CENTER")]
    kk.append(dz); yy+=146
    fr=frame("Archivo cargado",x0,yy,hw-32,52,stroke=t["border"],r=6); fr["children"]+=[glyph("",x0+14,yy+17,16,t["text2"]),text("rackpulse-export-2026-11-28.zip",x0+42,yy+8,13,t["text"],600,MONO),text("18,4 MB · subido hace 1 min",x0+42,yy+28,11,t["text2"])]
    pl,_=pill("Validado con avisos",x0+hw-32-150,yy+16,t["poe"],th); fr["children"]+=pl; kk.append(fr); yy+=66
    kk.append(text("Estado de validación",x0,yy,13,t["text"],700)); yy+=26
    for ok,msg in [(1,"Esquema RackPulse v2 válido"),(1,"2 organizaciones · 4 proyectos"),(1,"6 racks · 412 dispositivos · 3.106 puertos"),(0,"3 dispositivos con MAC duplicada (se omitirán)"),(1,"6 planos de planta (PNG / WEBP)")]:
        kk.append(glyph(G["check"] if ok else G["warn"],x0,yy+2,13,t["up"] if ok else t["poe"])); kk.append(text(msg,x0+24,yy,12,t["text"])); yy+=26
    yy+=8; kk.append(button(th,x0,yy,"Volver a validar",glyph_ch="",w=160)); kk.append(button(th,x0+172,yy,"Importar",primary=True,glyph_ch=G["imp"],w=130))
    k.append(c)

# ------------------------------------------------------------------ PAGOS
CLIENTS=[("Clínica Sur S.A.","dra.vega@clinicasur.es",[("24x7 ACTIVO","down",True),("SLA Crítico","down",False),("Trato Especial","poe",False)],"Asistencia 24x7 Premium","1.250,00 €/mes",("Pagado","up"),"01/12/2026"),
         ("Acme Industrial S.L.","it@acme-industrial.es",[("24x7 ACTIVO","down",True),("SLA Crítico","down",False)],"Asistencia 24x7","890,00 €/mes",("Pagado","up"),"15/01/2027"),
         ("Hotel Miramar","direccion@hotelmiramar.es",[("24x7 ACTIVO","down",True),("Trato Especial","poe",False)],"Asistencia 24x7","690,00 €/mes",("Pendiente","poe"),"05/12/2026"),
         ("Logística Henares","sistemas@logihenares.es",[("24x7 ACTIVO","down",True)],"Asistencia 24x7","590,00 €/mes",("Pagado","up"),"20/02/2027"),
         ("Acme Retail","retail@acme.es",[("Activo","up",False)],"Profesional","290,00 €/mes",("Pagado","up"),"10/03/2027"),
         ("Colegio San Rafael","admin@colegiosanrafael.es",[("Trato Especial","poe",False),("Renovación próxima","accent",False)],"Profesional","190,00 €/mes",("Vencido","down"),"30/11/2026"),
         ("Estudio Arquia","hola@arquia.es",[("Activo","up",False)],"Básico","49,00 €/mes",("Pagado","up"),"02/04/2027")]
def scr_billing(th,X,Y,k,panel=False):
    t=T[th]; cx=X+244; cw=1172
    k+=page_head(th,cx,Y+48,["Acme Industrial","Pagos y suscripciones"],"Pagos y suscripciones","Asistencia 24x7")
    k.append(button(th,cx+cw-110,Y+76,"Exportar",glyph_ch=G["export"],w=110))
    kp=[("MRR","4.949 €","accent"),("Clientes 24x7","4","down"),("Renovaciones próximas","3","poe"),("Impagos","1","down")]
    tw_=(cw-36)/4
    for i,(lab,v,c_) in enumerate(kp):
        x=cx+i*(tw_+12); c=card2(th,"KPI · "+lab,x,Y+120,tw_,78); c["children"]+=[text(lab,x+16,Y+132,12,t["text2"]),text(v,x+16,Y+152,24,t[c_],700,MONO)]; k.append(c)
    k.append(searchbox(th,cx,Y+214,260,None,"Buscar cliente")); xx=cx+272
    for lab,on in [("Asistencia 24x7",True),("Trato especial",False),("Activo",False),("Renovación próxima",False)]:
        f,w=chip(th,xx,Y+217,lab,on,c=t["down"] if lab=="Asistencia 24x7" else None); k.append(f); xx+=w+8
    tw=cw-(436 if panel else 0)
    if panel: cols=[("Cliente",210),("Etiquetas",250),("Estado",120),("Renov.",120)]
    else: cols=[("Cliente",230),("Etiquetas",330),("Plan",190),("Importe",120),("Estado pago",110),("Renovación",110)]
    rows=[]
    for n,mail,tags,plan,amt,st,ren in CLIENTS:
        if panel: rows.append([dict(t=n,k="sub",s=plan),dict(k="badges",items=tags[:2]),dict(t=st[0],k="pill",c=st[1]),dict(t=ren,k="mono")])
        else: rows.append([dict(t=n,k="sub",s=mail),dict(k="badges",items=tags),plan,dict(t=amt,k="mono"),dict(t=st[0],k="pill",c=st[1]),dict(t=ren,k="mono")])
    k.append(table(th,cx,Y+260,tw,cols,rows,sel=0 if panel else None,hov=None if panel else 0,rh=50,name="DataGrid · Clientes y suscripciones",pager="1–7 de 7 clientes",rowlinks={0:S(th,"billing_client")}))
    if panel:
        px=cx+cw-420; c=frame("Ficha lateral del cliente · Clínica Sur S.A.",px,Y+120,420,H2-120-16,fill=t["elev"],stroke=t["border"],r=8,effects=shadow(t["shadow"],6,20)); kk=c["children"]; x0=px+20; fw=380
        kk.append(iconbtn(th,px+420-44,Y+130,G["close"],link=S(th,"billing"),tip="Cerrar ficha"))
        kk.append(rect("IconTile",x0,Y+140,44,44,fill=t["down"],fop=0.14,r=8)); kk.append(glyph(G["shield"],x0+13,Y+153,18,t["down"]))
        kk.append(text("Clínica Sur S.A.",x0+56,Y+138,17,t["text"],700)); kk.append(text("Asistencia 24x7 Premium · 1.250,00 €/mes",x0+56,Y+162,12,t["text2"]))
        xx=x0
        for lab,c_,solid in CLIENTS[0][2]:
            bl,bw=badge(th,xx,Y+196,lab,t[c_],solid); kk+=bl; xx+=bw+6
        kk+=kv(th,x0,Y+230,[("Contacto","Dra. Elena Vega"),("Teléfono VIP","+34 910 000 247"),("Estado de pago","Pagado · 01/11/2026"),("Renovación","01/12/2026")],12,120)
        yy=Y+332
        b1=frame("Bloque · Comentarios de trato especial del cliente",x0,yy,fw,196,fill=t["poe"],fop=0.12,stroke=t["poe"],r=8); bk=b1["children"]
        bk+= [glyph(G["star"],x0+14,yy+14,15,t["poe"]),text("Comentarios de trato especial del cliente",x0+38,yy+12,14,t["text"],700),
              text("• Protocolo VIP: respuesta < 15 min, técnico senior asignado (Iván Ruiz).\n• Canal directo: línea 24x7 +34 910 000 247 y Teams «Clínica Sur – Soporte».\n• Prioridad P1 para quirófanos y urgencias; avisar a la Dra. Vega antes de cualquier corte.",x0+14,yy+42,12,t["text"],w=fw-28,lh=19)]
        e1=frame("Editar comentario",x0+14,yy+170,60,18); e1["children"]+=[glyph(G["edit"],x0+14,yy+172,11,t["accent"]),text("Editar",x0+30,yy+170,12,t["accent"],600)]; bk.append(e1)
        kk.append(b1); yy+=210
        b2=frame("Bloque · Comentarios sobre el local del cliente",x0,yy,fw,212,fill=t["accent"],fop=0.10,stroke=t["accent"],r=8); bk=b2["children"]
        bk+= [glyph(G["home"],x0+14,yy+14,15,t["accent"]),text("Comentarios sobre el local del cliente",x0+38,yy+12,14,t["text"],700),
              text("• Acceso: entrada por muelle de servicio (C/ Sur 14), identificarse en recepción con DNI.\n• Llaves del CPD en conserjería (llavero rojo n.º 7); requiere firma.\n• Horario de entrada al CPD: 07:00–22:00; fuera de horario, aviso previo a seguridad.\n• CPD en sótano -1, suelo técnico y climatización redundante; no usar ascensor de camillas.",x0+14,yy+42,12,t["text"],w=fw-28,lh=19)]
        e2=frame("Editar comentario",x0+14,yy+186,60,18); e2["children"]+=[glyph(G["edit"],x0+14,yy+188,11,t["accent"]),text("Editar",x0+30,yy+186,12,t["accent"],600)]; bk.append(e2)
        kk.append(b2)
        k.append(c)

BUILDERS={"loc_map":scr_loc_map,"loc_floor":scr_loc_floor,"rack_floor":scr_rack_floor,"rack_editor":scr_rack_editor,"rack_editor_back":lambda th,X,Y,k:scr_rack_editor(th,X,Y,k,True),
 "net_vlan":scr_net_vlan,"net_vlan_modal":scr_net_vlan_modal,"net_wlan":scr_net_wlan,"net_assign":scr_net_assign,"res_devices":scr_res_devices,"res_ports":scr_res_ports,
 "activity":scr_activity,"lib":scr_lib,"lib_modal":scr_lib_modal,"projects":scr_projects,"project_detail":scr_project_detail,"users":scr_users,"users_modal":scr_users_modal,
 "loc_cable":scr_loc_cable,"settings":scr_settings,"settings_io":scr_settings_io,"billing":scr_billing,"billing_client":lambda th,X,Y,k:scr_billing(th,X,Y,k,True)}
def screen2(th,key,X,Y,label):
    s=shell(th,X,Y,H2,ACTIVE[key],SID[(th,key)],nav_links(th,key),label,compact=key in COMPACT)
    BUILDERS[key](th,X,Y,s["children"]); return s
