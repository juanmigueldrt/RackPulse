from screens import *

# ---------------- 00 · Portada + mapa de flujo ----------------
def page_cover(ROWS,CODE,TT):
    from comp import G, line
    from ui import NAVITEMS
    t=T["dark"]; X,Y=0,0; FW,FH=3400,1500
    f=frame("Portada · Mapa de flujo navegable",X,Y,FW,FH,fill=t["canvas"]); kk=f["children"]
    kk.append(icon("Rack",X+80,Y+70,44,t["accent"]))
    kk.append(text("PatchDocu · RackPulse — Diseño UI completo (GATE-00)",X+140,Y+66,42,t["text"],700))
    kk.append(text("10 módulos · 32 pantallas × 2 temas (64) · WinUI 3 / Fluent 2 · tokens Dark y Light de UniFiTheme.xaml (+ RpLinkDownColor propuesto) · datos de MockNetworkDataService · mapa libre OpenStreetMap / MapLibre GL",X+80,Y+134,18,t["text2"]))
    # Sidebar (arquitectura de navegación)
    sx,sy=80,220
    sb=frame("Arquitectura de navegación (sidebar)",X+sx,Y+sy,420,1080,fill=t["surface"],stroke=t["border"],r=10); sk=sb["children"]
    sk.append(text("NAVEGACIÓN UNIFICADA (sidebar)",X+sx+24,Y+sy+20,13,t["text2"],700))
    sk.append(rect("Org",X+sx+24,Y+sy+50,372,52,stroke=t["border"],r=6)); sk.append(text("Organización / Proyecto activo ⌄",X+sx+40,Y+sy+66,14,t["text"],600))
    sk.append(rect("Buscar",X+sx+24,Y+sy+112,372,36,fill=t["canvas"],stroke=t["border"],r=6)); sk.append(text("Buscar (Ctrl+K)",X+sx+40,Y+sy+120,13,t["text2"]))
    yy=Y+sy+170
    for key,lab,ic,sub in NAVITEMS:
        if key=="sep": sk.append(rect("Sep",X+sx+24,yy+8,372,1,fill=t["border"])); sk.append(text("GESTIÓN Y CATÁLOGO",X+sx+24,yy+18,11,t["text2"],700)); yy+=44; continue
        if sub: sk.append(text("↳ "+lab,X+sx+70,yy,14,t["text2"])); yy+=30; continue
        sk.append(navicon(ic,X+sx+30,yy,18,t["accent"])); sk.append(text(lab,X+sx+62,yy,16,t["text"],600)); yy+=40
    sk.append(rect("Sep",X+sx+24,yy+10,372,1,fill=t["border"])); yy+=26
    sk.append(text("Pie: Tema Claro / Oscuro · versión · perfil",X+sx+24,yy,13,t["text2"]))
    sk.append(text("Editores (Plano, Rack en plano, Editor de Rack,\nAsignación de puertos) usan el rail compacto\n(48 px) con los mismos enlaces.",X+sx+24,yy+34,13,t["text2"],lh=20))
    kk.append(sb)
    # Tarjetas de módulos
    mods=[("1 · Locales","Pin",["loc_map","loc_floor","loc_cable"]),("2 · Racks","Rack",["rack_floor","rack_editor","rack_editor_back","racks","rack42","rack42sel","rack24","rack24sel","outlets","outlets_empty","endpoints","endpoints_empty"]),
          ("3 · Redes","",["net_vlan","net_vlan_modal","net_wlan","net_assign"]),("4 · Recursos","",["res_devices","res_ports"]),("5 · Actividad / Logs","",["activity"]),
          ("6 · Librería de dispositivos","",["lib","lib_modal"]),("7 · Proyectos","",["projects","project_detail"]),("8 · Usuarios y permisos","",["users","users_modal"]),
          ("9 · Configuración","",["settings","settings_io"]),("10 · Pagos y suscripciones 24x7","",["billing","billing_client"])]
    BW=660; pos={}
    layout={0:(560,220),1:(1260,220),2:(1960,220),3:(560,820),4:(1260,820),5:(1960,820),6:(560,1220),7:(1260,1220),8:(1960,1220),9:(2660,1220)}
    for i,(ttl,ic,keys) in enumerate(mods):
        bx,by=layout[i]; bh=60+len(keys)*30+16; pos[i]=(bx,by,BW,bh)
        b=frame("Módulo · "+ttl,X+bx,Y+by,BW,bh,fill=t["surface"],stroke=t["accent"] if i<2 else t["border"],r=10); bk=b["children"]
        bk.append(rect("IconTile",X+bx+20,Y+by+16,32,32,fill=t["accent"],fop=0.14,r=6)); bk.append(navicon(ic,X+bx+28,Y+by+24,16,t["accent"]))
        bk.append(text(ttl,X+bx+64,Y+by+20,18,t["text"],700))
        for j,k_ in enumerate(keys):
            bk.append(text(f"D{CODE[k_]:02d} / L{CODE[k_]:02d}",X+bx+24,Y+by+62+j*30,13,t["accent"],700,MONO)); bk.append(text(TT[k_],X+bx+120,Y+by+62+j*30,13,t["text"],w=BW-140))
        kk.append(b)
    ac=t["accent"]; cross=t["poe"]
    def C(pts,col_,lab,lp):
        kk.extend(connector([(X+a,Y+b) for a,b in pts],col_,lab,(X+lp[0],Y+lp[1]),col_,t["canvas"],th=3,fs=13,s=12))
    C([(1220,300),(1260,300)],ac,"Abrir plano → Rack en plano → Editar Rack",(900,190))
    C([(1500,656),(1500,740),(890,740),(890,820)],ac,"Rosetas / Equipos / Puertos → Recursos",(940,754))
    C([(1960,380),(1920,380)],cross,"Asignación de puertos en plano",(1934,440))
    C([(1220,880),(1260,880)],ac,"Trazas",(1196,840))
    # leyenda e índice
    lx,ly=2660,220
    leg=frame("Leyenda del flujo",X+lx,Y+ly,680,520,fill=t["surface"],stroke=t["border"],r=10); lk=leg["children"]
    lk.append(text("Cómo leer el flujo",X+lx+24,Y+ly+20,18,t["text"],600))
    for i,(c_,l_) in enumerate([(ac,"Interacción dentro del módulo (clic, pestaña, modal)"),(t["text2"],"Retorno (cerrar, cancelar, volver)"),(cross,"Enlace entre módulos / salto no adyacente"),(t["up"],"Sidebar: todas las pantallas enlazan los 10 módulos")]):
        lk.append(rect("Muestra",X+lx+24,Y+ly+70+i*34,40,4,fill=c_)); lk.append(text(l_,X+lx+80,Y+ly+60+i*34,14,t["text"]))
    lk.append(text("Prototipo: páginas 01 (Dark) y 02 (Light) › Present.\nFlujos de inicio: uno por fila/módulo en cada tema.\nTema: botón del pie del sidebar → misma pantalla en\nel otro tema (enlace entre páginas 01 ↔ 02).\nMapa de Locales: MapLibre GL + teselas OpenStreetMap,\natribución © OpenStreetMap contributors (sin Mapbox).",X+lx+24,Y+ly+216,14,t["text2"],lh=24))
    kk.append(leg)
    tw=frame("Aviso token",X+lx,Y+ly+540,680,180,fill=t["down"],fop=0.12,r=10); tk=tw["children"]
    tk.append(icon("Warning",X+lx+20,Y+ly+560,20,t["down"]))
    tk.append(text("Token propuesto (pendiente GATE-00): RpLinkDownColor",X+lx+52,Y+ly+558,15,t["down"],700))
    tk.append(text("Dark #FF5C5C · Light #D93636 — cables averiados anotados (ORC-271), chips y avisos,\nbadges «24x7 ACTIVO / SLA Crítico». Resto: tokens Rp* de M1.\nColores de VLAN y teselas de mapa son datos, no tokens.",X+lx+52,Y+ly+590,13,t["text"],lh=22))
    kk.append(tw)
    idx=frame("Índice",X+lx,Y+ly+740,680,240,fill=t["surface"],stroke=t["border"],r=10); ik=idx["children"]
    ik.append(text("Páginas del archivo",X+lx+24,Y+ly+760,18,t["text"],600))
    for i,l_ in enumerate(["00 · Portada y Mapa de Flujo","01 · Flujo Principal Dark — 32 pantallas + prototipo","02 · Flujo Principal Light — 32 pantallas + prototipo","03 · Catálogo PortTraceTooltip (Dark + Light)","04 · Componentes y Tokens (WinUI 3 + UniFiTheme)"]):
        ik.append(text(l_,X+lx+24,Y+ly+800+i*30,14,t["text"] if i else t["accent"]))
    kk.append(idx)
    kk.append(text("Datos: RackPulse.Mock · RACK-CPD-01 42U (7 equipos, 77%) · RACK-P1-01 24U (3 equipos, 63%) · 106 rosetas · 87 equipos · VLAN 10/20/30 coherentes con PortTraceTooltip.",X+80,Y+FH-70,15,t["text2"]))
    return {"id":"0:1","type":"CANVAS","name":"00 · Portada y Mapa de Flujo","backgroundColor":col("#0B0D10"),"children":[f]}

# ---------------- 02 · Catálogo PortTraceTooltip ----------------
CASES=[("Complete · cadena completa (4 saltos)","SW-Core-01",14,"Caso 1 del seed: SW-Core-01 p14 → PP-01 p14 → R-114 → PC-REC-002"),
       ("MissingPatchCord","PP-02",5,"Caso 2: PP-02 p5 sin latiguillo hacia switch (R-128 → AP-P1-SalaReuniones-03)"),
       ("NoWallOutlet","SW-Core-01",24,"Caso 3: PP-01 p24 no tiene roseta"),
       ("NoEndpoint","SW-Core-01",20,"Caso 4: roseta R-120 sin equipo"),
       ("Free · puerto libre","SW-Core-01",29,"Caso 5: SW-Core-01 p29 sin cable"),
       ("Uplink SFP+ (Complete)","SW-Core-01",49,"Caso 6: SW-Core-01 p49 ↔ SW-Core-02 p49, 10GbE"),
       ("Complete · PoE (cámara)","SW-Core-01",1,"Caso 7: SW-Core-01 p1 PoE → PP-01 p1 → R-101 → CAM-Entrada-01")]
def page_tooltips():
    secs=[]
    for i,th in enumerate(["dark","light"]):
        t=T[th]; Y0=i*800; kids=[]
        kids.append(text(("Dark" if th=="dark" else "Light")+" · PortTraceTooltip — catálogo de estados (TraceCompleteness)",0,Y0,32,t["text"],700))
        kids.append(text("Contrato: PortTraceDto { Hops: TraceHopDto[] (RackDevice · PatchPanel · WallOutlet · Endpoint), Completeness, WarningMessage }. Los saltos ausentes se dibujan con borde discontinuo; el aviso usa WarningMessage literal.",0,Y0+50,16,t["text2"],w=2900))
        for j,(lab,d,n,desc) in enumerate(CASES):
            x=j*410; y=Y0+130
            kids.append(text(lab,x,y,16,t["text"],700,w=380))
            kids.append(text(desc,x,y+26,12,t["text2"],w=360))
            kids.append(tooltip(th,x,y+80,resolve(d,n),f"{d} · Puerto {n}",name=f"PortTraceTooltip · {lab}"))
        secs.append(node("SECTION",("Dark" if th=="dark" else "Light")+" · PortTraceTooltip",-80,Y0-80,7*410+120,700,fill=t["canvas"],children=kids))
    return {"id":"0:3","type":"CANVAS","name":"02 · PortTraceTooltip — estados (Dark + Light)","backgroundColor":col("#16181D"),"children":secs}

# ---------------- 03 · Componentes y tokens ----------------
def page_components():
    secs=[]
    for i,th in enumerate(["dark","light"]):
        t=T[th]; X0=i*2300; kids=[]; y=0
        kids.append(text(("Dark (Default)" if th=="dark" else "Light")+" · Componentes WinUI 3 / Fluent 2 con tokens UniFiTheme.xaml",X0,y,30,t["text"],700)); y+=70
        # Tokens
        kids.append(text("Tokens de color (Rp*Color)",X0,y,18,t["text"],600)); y+=36
        toks=[("RpCanvasColor","canvas"),("RpSurfaceColor","surface"),("RpSurfaceHoverColor","hover"),("RpElevatedColor","elev"),("RpBorderColor","border"),("RpAccentColor","accent"),("RpAccentHoverColor","accentH"),("RpAccentPressedColor","accentP"),("RpOnAccentColor","on"),("RpLinkUpColor","up"),("RpPoeColor","poe"),("RpPortFreeColor","free"),("RpTextPrimaryColor","text"),("RpTextSecondaryColor","text2"),("RpLinkDownColor (PROPUESTO)","down")]
        for j,(nm,kk) in enumerate(toks):
            x=X0+(j%5)*420; yy=y+(j//5)*90
            kids.append(rect(f"Swatch {nm}",x,yy,64,64,fill=t[kk],stroke=t["border"],r=6))
            kids.append(text(nm,x+76,yy+12,13,t["down"] if "PROP" in nm else t["text"],600)); kids.append(text(t[kk],x+76,yy+34,12,t["text2"],family=MONO))
        y+=3*90+20
        kids.append(text("Tipografía (RpFontFamily = Segoe UI Variable · RpMonoFontFamily = Cascadia Code, Consolas — en el lienzo se usa Consolas)",X0,y,18,t["text"],600)); y+=40
        for nm,sz,wt,fam,s in [("RpTitleTextStyle · 20 SemiBold",20,600,SEG,"RACK-CPD-01"),("RpSubtitleTextStyle · 14 SemiBold",14,600,SEG,"Equipos del rack"),("RpBodyTextStyle · 13",13,400,SEG,"Planta 0 - Recepción"),("RpCaptionTextStyle · 11",11,400,SEG,"Pasa el ratón por un puerto para ver su traza"),("RpMonoTextStyle · 12",12,400,MONO,"02:4E:4D:00:00:0C · 10.1.20.17")]:
            kids.append(text(nm,X0,y+4,12,t["text2"])); kids.append(text(s,X0+320,y,sz,t["text"] if "Caption" not in nm else t["text2"],wt,fam)); y+=36
        y+=24
        # Chasis
        kids.append(text("Chasis del RackCanvas (1U = 34 px · ancho 700 px) — variantes",X0,y,18,t["text"],600)); y+=40
        R42=RACKS[0]; R24=RACKS[1]
        variants=[("SwitchChassis / 48 RJ45 + 4 SFP+ (PoE)",DEV["SW-Core-01"][1],False),("SwitchChassis / 48 RJ45 + 4 SFP+ (con deshabilitados)",DEV["SW-Core-02"][1],False),("SwitchChassis / 24 RJ45 + 2 SFP+",DEV["SW-Access-01"][1],False),
                  ("PatchPanelChassis / 1U · 24 puertos",DEV["PP-01"][1],False),("PatchPanelChassis / 2U · 48 puertos",DEV["PP-03"][1],False),("RouterChassis / 8 RJ45 + 2 SFP+ (LAN/WAN)",DEV["RT-Edge-01"][1],False),("SwitchChassis · estado Seleccionado + hover de puerto",DEV["SW-Core-01"][1],True)]
        for nm,d,sel in variants:
            kids.append(text(nm,X0,y+8,13,t["text2"],w=300))
            c=chassis(th,d,X0+320,y,selected=sel,hover=14 if sel else None,name=nm); c["type"]="COMPONENT"
            kids.append(c); y+=d["h"]*34+18
        y+=20
        # Estados de puerto
        kids.append(text("Estados de puerto (PortLinkState + PoE + medio)",X0,y,18,t["text"],600)); y+=40
        sts=[("Up",dict(state="up",poe=False,medium="Rj45")),("Up + PoE",dict(state="up",poe=True,medium="Rj45")),("Incompleto (ámbar RpPoe, ORC-271)",dict(state="down",poe=False,medium="Rj45")),("Free",dict(state="free",poe=False,medium="Rj45")),("Disabled",dict(state="disabled",poe=False,medium="Rj45")),("SFP+ Up",dict(state="up",poe=False,medium="SfpPlus")),("SFP+ Free",dict(state="free",poe=False,medium="SfpPlus")),("Hover / foco",dict(state="up",poe=True,medium="Rj45"))]
        for j,(nm,p) in enumerate(sts):
            x=X0+j*250; p=dict(p,n=0)
            kids+=port_node(th,p,x,y,40 if p["medium"]=="SfpPlus" else 28,22,ring=nm.startswith("Hover"))
            kids.append(text(nm,x+56,y+3,13,t["text"]))
        y+=70
        # Controles
        kids.append(text("Controles (NavigationView, botones, entrada, ListView, badges)",X0,y,18,t["text"],600)); y+=44
        x=X0
        for st,fill in [("Rest",None),("PointerOver",t["hover"]),("Selected",t["hover"])]:
            it=frame(f"NavigationViewItem · {st}",x,y,212,36,fill=fill,r=4)
            if st=="Selected": it["children"].append(rect("SelectionIndicator",x+2,y+10,3,16,fill=t["accent"],r=1.5))
            it["children"]+= [icon("Rack",x+14,y+10,16,t["text"]),text(f"Racks · {st}",x+44,y+8,14,t["text"],600 if st=="Selected" else 400)]
            it["type"]="COMPONENT"; kids.append(it); x+=232
        y+=56; x=X0
        for lab,prim,fillc in [("Primario · Rest",True,t["accent"]),("Primario · PointerOver",True,t["accentH"]),("Primario · Pressed",True,t["accentP"]),("Sutil · Rest",False,None),("Sutil · PointerOver",False,t["hover"])]:
            b=button(th,x,y,lab,primary=prim,w=190)
            if fillc: b["fills"]=[paint(fillc)]
            b["type"]="COMPONENT"; kids.append(b); x+=210
        y+=56
        sb=searchbox(th,X0,y,340,None,"Buscar por código, ubicación o equipo"); sb["type"]="COMPONENT"; kids.append(sb)
        sb2=searchbox(th,X0+360,y,340,"R-999"); sb2["type"]="COMPONENT"; kids.append(sb2)
        cb=combo(th,X0+720,y,180,"Planta: Todas"); cb["type"]="COMPONENT"; kids.append(cb)
        kids.append(toggle(th,X0+920,y,"Off")); kids.append(toggle(th,X0+1060,y,"On",on=True))
        y+=56; x=X0
        for lab,ck in [("Completa","up"),("Sin latiguillo","down"),("Sin roseta","down"),("Sin equipo","down"),("Puerto libre","free"),("Uplink SFP+","accent"),("Sin equipo (tabla)","text2")]:
            pl,pw=pill(lab,x,y,t[ck],th); kids+=pl; x+=pw+16
        y+=44
        for st,fill,fo in [("Rest",None,None),("PointerOver",t["hover"],None),("Selected",t["accent"],0.14)]:
            r_=frame(f"ListViewItem · {st}",X0,y,820,40,fill=fill,fop=fo,stroke=t["border"])
            if st=="Selected": r_["children"].append(rect("SelectionIndicator",X0+3,y+12,3,16,fill=t["accent"],r=1.5))
            r_["children"]+= [text("R-114",X0+16,y+11,13,t["text"],700,MONO),text("Planta 0 - Recepción",X0+116,y+11,13,t["text"]),text(f"ListViewItem · {st}",X0+600,y+11,12,t["text2"])]
            r_["type"]="COMPONENT"; kids.append(r_); y+=48
        y+=20
        kids.append(legend(th,X0,y,336))
        tt=tooltip(th,X0+380,y,resolve("SW-Core-01",14),"SW-Core-01 · Puerto 14",name="PortTraceTooltip (componente)"); tt["type"]="COMPONENT"; kids.append(tt)
        y+=tt["absoluteBoundingBox"]["height"]+40
        secs.append(node("SECTION",("Dark" if th=="dark" else "Light")+" · Componentes y tokens",X0-80,-80,2200,y+120,fill=t["canvas"],children=kids))
    return {"id":"0:4","type":"CANVAS","name":"03 · Componentes y tokens (WinUI 3 + UniFiTheme)","backgroundColor":col("#16181D"),"children":secs}
