import json, sys, os
from screens import screen, HEIGHT, TITLES
from mods import screen2, TITLES2, H2
from comp import *
from reg import SID, ALL
TT=dict(TITLES); TT.update(TITLES2)
GAP=360; COLW=1440+GAP
ROWS=[("1 · Locales → Plano → Rack en plano → Editor de Rack (flujo físico)",["loc_map","loc_floor","rack_floor","rack_editor","rack_editor_back"],
        [("loc_map","loc_floor","Abrir plano (tooltip / tarjeta)"),("loc_floor","rack_floor","Clic RACK-CPD-01"),("rack_floor","rack_editor","Editar Rack / Configurar rack"),("rack_editor","rack_editor_back","Frontal → Trasero"),("rack_editor_back","rack_editor","Trasero → Frontal")]),
      ("2 · Racks — Lista y detalle (pantallas existentes de RackPulse)",["racks","rack42","rack42sel","rack24","rack24sel"],
        [("racks","rack42","Clic tarjeta"),("rack42","racks","Volver"),("rack42","rack42sel","Clic SW-Core-01"),("rack42sel","rack42","Deseleccionar"),("rack24","rack24sel","Clic SW-P1-01"),("rack24sel","rack24","Deseleccionar")]),
      ("2b · Racks › Rosetas y Equipos (existentes)",["outlets","outlets_empty","endpoints","endpoints_empty"],
        [("outlets","outlets_empty","Buscar «R-999»"),("outlets_empty","outlets","Limpiar"),("endpoints","endpoints_empty","Buscar sin coincidencias"),("endpoints_empty","endpoints","Limpiar")]),
      ("3 · Redes — LAN/VLAN ↔ Modal ↔ WLAN ↔ Asignación en plano",["net_vlan","net_vlan_modal","net_wlan","net_assign"],
        [("net_vlan","net_vlan_modal","+ Añadir / Editar"),("net_vlan_modal","net_vlan","Guardar / Cancelar"),("net_vlan_modal","net_wlan","Pestaña WLAN (vía lista)"),("net_wlan","net_assign","Asignar en plano")]),
      ("4–5 · Recursos (Dispositivos ↔ Puertos/Conexiones) y Actividad / Logs",["res_devices","res_ports","activity"],
        [("res_devices","res_ports","Pestaña Puertos / Conexiones"),("res_ports","res_devices","Pestaña Dispositivos"),("res_ports","activity","Sidebar › Actividad")]),
      ("6–7 · Librería de dispositivos → Editor  ·  Proyectos → Detalle",["lib","lib_modal","projects","project_detail"],
        [("lib","lib_modal","+ Crear / Editar"),("lib_modal","lib","Guardar / Cancelar"),("lib_modal","projects","Sidebar › Proyectos"),("projects","project_detail","Abrir / Crear proyecto"),("project_detail","projects","Breadcrumb")]),
      ("8–9 · Usuarios → Modal Añadir  ·  Configuración (Tema + Mapa libre ↔ Importar/Exportar)",["users","users_modal","settings","settings_io"],
        [("users","users_modal","+ Añadir usuario"),("users_modal","users","Cancelar / Añadir"),("users_modal","settings","Sidebar › Configuración"),("settings","settings_io","Pestaña Importar y Exportar"),("settings_io","settings","Pestaña Apariencia")]),
      ("10 · Pagos y suscripciones (Asistencia 24x7) → Ficha de cliente",["billing","billing_client"],
        [("billing","billing_client","Clic cliente 24x7"),("billing_client","billing","Cerrar ficha")]),
      ("11 · Edición de local — Trazado de cable UTP ortogonal (clic-mover-clic · codos 90° en L)",["loc_cable"],[])]
ORDER=[k for _,ks,_ in ROWS for k in ks]
CODE={k:i+1 for i,k in enumerate(ORDER)}
def hgt(k): return HEIGHT.get(k,H2)

def theme_page(th,pid):
    t=T[th]; ac=t["accent"]; fg=t["text"]; fg2=t["text2"]; bg="#0B0D10" if th=="dark" else "#E3E6EB"; kids=[]
    P="D" if th=="dark" else "L"
    kids.append(text(("TEMA OSCURO (Default)" if th=="dark" else "TEMA CLARO (Light)")+f" · Flujo principal navegable — {len(ORDER)} pantallas",0,-300,44,fg,700,name="Título página"))
    kids.append(text("Flechas = interacciones de prototipo reales (Prototype › Present). Sidebar en todas las pantallas: Locales · Racks (Rosetas, Equipos) · Redes (LAN/VLAN, WLAN) · Recursos · Actividad / Logs · Librería · Proyectos · Usuarios · Configuración · Pagos 24x7. Botón de tema del pie → misma pantalla en la página "+("02 (Light)." if th=="dark" else "01 (Dark)."),0,-236,18,fg2,w=8000,name="Subtítulo página"))
    y=0; starts=[]
    for title,keys,arrows in ROWS:
        rh=max(hgt(k) for k in keys)
        kids.append(text(title,0,y,30,fg,700,name="Fila · "+title))
        sy=y+110; xs={}
        for i,k in enumerate(keys):
            x=i*COLW; xs[k]=x
            kids.append(text(f"{P}{CODE[k]:02d} · {TT[k]}",x,sy-48,24,fg,700,name="Etiqueta pantalla"))
            s=screen(th,k,x,sy) if k in HEIGHT else screen2(th,k,x,sy,"")
            s["name"]=f"{'Dark' if th=='dark' else 'Light'} / {P}{CODE[k]:02d} {TT[k]}"
            kids.append(s)
        starts.append((SID[(th,keys[0])],f"{'Dark' if th=='dark' else 'Light'} – {title.split(' · ')[0]} · {TT[keys[0]].split(' · ')[0]}"))
        fw_off=0; back_off=0
        for a,b,lab in arrows:
            ia,ib=keys.index(a) if a in keys else None,keys.index(b) if b in keys else None
            if ia is None or ib is None: continue
            if ib==ia+1:
                yy=sy+220+(0 if True else 0)
                kids.extend(connector([(xs[a]+1440,yy),(xs[b],yy)],ac,lab,(xs[a]+1440+16,yy-48),ac,bg,th=4,fs=18,s=20))
            elif ib==ia-1:
                yy=sy+420
                kids.extend(connector([(xs[a],yy),(xs[b]+1440,yy)],t["text2"],lab,(xs[b]+1440+16,yy+12),t["text2"],bg,th=3,fs=16,s=18))
            else:
                top=sy-90
                kids.extend(connector([(xs[a]+720,sy),(xs[a]+720,top),(xs[b]+720,top),(xs[b]+720,sy)],t["poe"],lab,(xs[a]+760,top-20),t["poe"],bg,th=3,fs=16,s=18))
        y=sy+rh+300
    W_=5*COLW
    sec=node("SECTION",("Dark" if th=="dark" else "Light")+" · Flujo principal",-200,-380,W_+200,y+380,fill=bg,children=kids)
    page={"id":pid,"type":"CANVAS","name":("01 · Flujo Principal Dark" if th=="dark" else "02 · Flujo Principal Light"),"backgroundColor":col("#16181D" if th=="dark" else "#C9CED6"),"children":[sec],
          "flowStartingPoints":[{"nodeId":n,"name":nm} for n,nm in starts]}
    return page

def variables_json():
    toks=[("RpCanvasColor","canvas"),("RpSurfaceColor","surface"),("RpSurfaceHoverColor","hover"),("RpElevatedColor","elev"),("RpBorderColor","border"),("RpAccentColor","accent"),("RpAccentHoverColor","accentH"),("RpAccentPressedColor","accentP"),("RpOnAccentColor","on"),("RpLinkUpColor","up"),("RpPoeColor","poe"),("RpPortFreeColor","free"),("RpTextPrimaryColor","text"),("RpTextSecondaryColor","text2"),("RpLinkDownColor (PROPUESTO)","down")]
    V={}; ids=[]
    for i,(n,k) in enumerate(toks):
        vid=f"VariableID:{i+1}"; ids.append(vid)
        V[vid]={"id":vid,"name":"Color/"+n,"variableCollectionId":"VariableCollectionId:1","resolvedType":"COLOR","description":"Token nuevo propuesto para GATE-00: puertos Down / traza incompleta. No existe en UniFiTheme.xaml de M1." if "PROP" in n else "",
                "valuesByMode":{"m1":col(T["dark"][k]),"m2":col(T["light"][k])}}
    extra=[("Metric/RpCornerRadius","FLOAT",6),("Metric/RpSpacingS","FLOAT",8),("Metric/RpSpacingM","FLOAT",16),("Metric/RpSpacingL","FLOAT",24),("Font/RpFontFamily","STRING","Segoe UI Variable"),("Font/RpMonoFontFamily","STRING","Cascadia Code, Consolas")]
    for j,(n,tp,v) in enumerate(extra):
        vid=f"VariableID:{len(toks)+j+1}"; ids.append(vid)
        V[vid]={"id":vid,"name":n,"variableCollectionId":"VariableCollectionId:1","resolvedType":tp,"description":"","valuesByMode":{"m1":v,"m2":v}}
    return {"meta":{"variableCollections":{"VariableCollectionId:1":{"id":"VariableCollectionId:1","name":"UniFiTheme (Rp*)","modes":[{"modeId":"m1","name":"Dark"},{"modeId":"m2","name":"Light"}],"defaultModeId":"m1","variableIds":ids}},"variables":V}}

if __name__=="__main__":
    from pages import page_cover,page_tooltips,page_components
    tp=page_tooltips(); tp["name"]="03 · Catálogo PortTraceTooltip (Dark + Light)"
    cp=page_components(); cp["name"]="04 · Componentes y Tokens (WinUI 3 + UniFiTheme)"
    pages=[page_cover(ROWS,CODE,TT),theme_page("dark","0:2"),theme_page("light","0:5"),tp,cp]
    out=sys.argv[1] if len(sys.argv)>1 else "RackPulse.json"
    doc={"name":"RackPulse","document":{"id":"0:0","type":"DOCUMENT","children":pages}}
    json.dump(doc,open(out,"w",encoding="utf-8"),ensure_ascii=False)
    json.dump(variables_json(),open(out.replace(".json",".variables.json"),"w",encoding="utf-8"),ensure_ascii=False)
    json.dump({"order":ORDER,"code":CODE,"titles":TT},open("screens_index.json","w",encoding="utf-8"),ensure_ascii=False)
    print("ok",len(ORDER))
