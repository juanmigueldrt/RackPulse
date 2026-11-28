from ui import *
from reg import SID, nav_links, other
KEYS=["racks","rack42","rack42sel","rack24","rack24sel","outlets","outlets_empty","endpoints","endpoints_empty"]
TITLES={"racks":"Lista de Racks","rack42":"Detalle RACK-CPD-01 (42U)","rack42sel":"RACK-CPD-01 · SW-Core-01 seleccionado + PortTraceTooltip","rack24":"Detalle RACK-P1-01 (24U)","rack24sel":"RACK-P1-01 · SW-P1-01 seleccionado + Uplink SFP+",
        "outlets":"Rosetas · fila seleccionada","outlets_empty":"Rosetas · estado vacío","endpoints":"Equipos · fila seleccionada","endpoints_empty":"Equipos · estado vacío"}
HEIGHT={"racks":900,"rack42":42*UH+72+176+24,"rack42sel":42*UH+72+176+24,"rack24":900,"rack24sel":900,"outlets":900,"outlets_empty":900,"endpoints":900,"endpoints_empty":900}
HEIGHT["rack24"]=HEIGHT["rack24sel"]=max(900,24*UH+72+176+24)
R42,R24=RACKS
def screen(th,key,X,Y):
    t=T[th]; H=HEIGHT[key]; active="racks" if key.startswith("rack") else "outlets" if key.startswith("outlets") else "endpoints"
    s=shell(th,X,Y,H,active,SID[(th,key)],nav_links(th,key),f"{'Dark' if th=='dark' else 'Light'} / {KEYS.index(key)+1:02d} {TITLES[key]}")
    k=s["children"]; cx=X+244; cy=Y+56
    if key=="racks":
        k+=header(th,cx,cy,"Racks","2 racks")
        for i,r in enumerate(RACKS):
            x=cx+i*(382+16); y=cy+48; hov=i==0
            c=frame(f"RackCard · {r['name']}"+(" (PointerOver)" if hov else ""),x,y,382,138,fill=t["hover"] if hov else t["surface"],stroke=t["accent"] if hov else t["border"],r=6,link=SID[(th,"rack42" if i==0 else "rack24")])
            kk=c["children"]
            kk.append(icon("Rack",x+16,y+16,20,t["text2"])); kk.append(text(r["name"],x+46,y+16,16,t["text"],600,MONO))
            kk.append(text(r["loc"],x+16,y+44,13,t["text2"]))
            stats=[f"{r['H']}U",f"{len(r['devices'])} equipos",f"{r['used']} / {r['total']} puertos"]; sx=x+16
            for st in stats: kk.append(text(st,sx,y+74,13,t["text"])); sx+=twidth(st,13)+18
            pct=round(r["used"]*100/r["total"])
            kk.append(rect("Ocupación/Track",x+16,y+112,382-32-48,5,fill=t["border"],r=2.5))
            kk.append(rect("Ocupación/Fill",x+16,y+112,(382-32-48)*pct/100,5,fill=t["up"],r=2.5))
            kk.append(text(f"{pct}%",x+382-16-36,y+104,12,t["text2"],w=36,align="RIGHT",family=MONO))
            k.append(c)
        k.append(text("Pasa el ratón por una tarjeta (PointerOver: borde de acento) y haz clic para abrir el detalle del rack.",cx,cy+206,12,t["text2"],name="Nota de interacción"))
    elif key.startswith("rack"):
        r=R42 if key.startswith("rack42") else R24
        selname={"rack42sel":"SW-Core-01","rack24sel":"SW-P1-01"}.get(key)
        hover={"rack42sel":14,"rack24sel":25}.get(key)
        k+=header(th,cx,cy,r["name"],None,crumb=r["name"],crumb_link=SID[(th,"racks")])
        pct=round(r["used"]*100/r["total"])
        sx=cx+twidth(r["name"],20,SEG,600)+16
        k.append(text(r["loc"],sx,cy+47,13,t["text2"]))
        st=[f"{r['H']}U",f"{len(r['devices'])} equipos",f"{r['used']} / {r['total']} puertos",f"{pct}% ocupación"]; px=cx
        for s_ in st:
            pl,pw=pill(s_,px,cy+82,t["text2"],th,0.12,12); k+=pl; px+=pw+8
        selkey="rack42sel" if r is R42 else "rack24sel"; basekey="rack42" if r is R42 else "rack24"
        links={selname or ("SW-Core-01" if r is R42 else "SW-P1-01"):SID[(th,selkey)]}
        rc=rack_canvas(th,r,cx,Y+176,sel=selname,hover=hover,links=links); k.append(rc)
        px_=cx+820+16; pw_=336; py=Y+176
        if selname:
            d=next(d for d in r["devices"] if d["name"]==selname)
            ports=d["ports"]; nrj=sum(p["medium"]=="Rj45" for p in ports); nsf=len(ports)-nrj
            cnt=lambda s:sum(p["state"]==s for p in ports)
            c=card(f"Panel lateral · Equipo seleccionado ({selname})",px_,py,pw_,430,th); kk=c["children"]
            kk.append(rect("IconTile",px_+16,py+16,40,40,fill=t["accent"],fop=0.14,r=6)); kk.append(icon(d["kind"],px_+26,py+26,20,t["accent"]))
            kk.append(text(d["name"],px_+68,py+16,16,t["text"],700,MONO)); kk.append(text(d["model"],px_+68,py+40,12,t["text2"]))
            cb=frame("Cerrar selección",px_+pw_-44,py+12,32,32,r=6,link=SID[(th,basekey)]); cb["children"].append(glyph("",px_+pw_-35,py+21,14,t["text2"],"Glyph E711")); kk.append(cb)
            kk.append(rect("Divider",px_+16,py+72,pw_-32,1,fill=t["border"]))
            kk+=kv(th,px_+16,py+86,[("Tipo",{"Switch":"Switch","Router":"Router","PatchPanel":"Patch panel"}[d["kind"]]),("Posición",f"U{d['pos']} · {d['h']}U"),("Puertos",f"{nrj} RJ45 + {nsf} SFP+"),("Activos",str(cnt("up"))),("Traza incompleta",str(cnt("down"))),("Libres",str(cnt("free"))),("Deshabilitados",str(cnt("disabled"))),("PoE","Sí" if any(p["poe"] for p in ports) else "No")])
            kk.append(text("Puertos con traza incompleta",px_+16,py+284,12,t["text"],600))
            dx=px_+16; dy=py+306
            for p in [p for p in ports if p["state"]=="down"]:
                lab=str(p["n"]); w=twidth(lab,11,MONO)+14
                if dx+w>px_+pw_-16: dx=px_+16; dy+=26
                kk.append(rect("Chip",dx,dy,w,20,fill=t["down"],fop=0.14,r=4)); kk.append(text(lab,dx+7,dy+3,11,t["down"],600,MONO)); dx+=w+6
            kk.append(text("Pasa el ratón por un puerto para ver su traza; clic para fijarla.",px_+16,py+372,11,t["text2"],w=pw_-32))
            kk.append(button(th,px_+16,py+386-0+8,"Deseleccionar",link=SID[(th,basekey)],glyph_ch=""))
            k.append(c); k.append(legend(th,px_,py+446,pw_))
            # Tooltip anclado al puerto
            pxp,pyp=port_xy(r,cx,Y+176,selname,hover)
            tr=resolve(selname,hover)
            tt=tooltip(th,pxp+30,pyp+22,tr,f"{selname} · Puerto {hover}",name=f"PortTraceTooltip (hover puerto {hover})")
            k.append(rect("Puntero del tooltip",pxp+6,pyp+14,2,8,fill=t["accent"]))
            k.append(tt)
        else:
            c=card("Panel lateral · Sin selección",px_,py,pw_,128,th); kk=c["children"]
            kk.append(icon(r["devices"][1]["kind"],px_+16,py+18,20,t["text2"]))
            kk.append(text("Ningún equipo seleccionado",px_+46,py+18,14,t["text"],600))
            kk.append(text("Haz clic en un equipo del rack para ver sus detalles. Pasa el ratón por un puerto para ver su traza física.",px_+16,py+52,12,t["text2"],w=pw_-32))
            k.append(c)
            c2=card("Equipos del rack",px_,py+144,pw_,48+len(r["devices"])*36,th); kk=c2["children"]
            kk.append(text(f"Equipos del rack · {len(r['devices'])}",px_+16,py+158,14,t["text"],600))
            for i,d in enumerate(r["devices"]):
                yy=py+144+44+i*36
                row=frame(f"Fila equipo · {d['name']}",px_+8,yy,pw_-16,32,r=4,link=links.get(d["name"]))
                row["children"]+= [icon(d["kind"],px_+18,yy+8,16,t["text2"]),text(d["name"],px_+44,yy+8,12,t["text"],700,MONO),text(f"U{d['pos']}"+(f"–{d['pos']+d['h']-1}" if d['h']>1 else ""),px_+pw_-70,yy+8,12,t["text2"],w=52,align="RIGHT",family=MONO)]
                kk.append(row)
            k.append(c2); k.append(legend(th,px_,py+144+48+len(r["devices"])*36+16,pw_))
    else:
        outlets=key.startswith("outlets"); empty=key.endswith("empty")
        title="Rosetas" if outlets else "Equipos"
        count=("0 rosetas" if outlets else "0 equipos") if empty else ("106 rosetas" if outlets else "87 equipos")
        k+=header(th,cx,cy,title,count)
        full=SID[(th,"outlets" if outlets else "endpoints")]; emp=SID[(th,"outlets_empty" if outlets else "endpoints_empty")]
        q=("R-999" if outlets else "impresora planta 3") if empty else None
        k.append(searchbox(th,cx,cy+44,340,q,"Buscar por código, ubicación o equipo" if outlets else "Buscar por nombre, IP, MAC o persona",link=None if empty else emp))
        if outlets:
            k.append(combo(th,cx+352,cy+44,180,"Planta: Todas")); k.append(toggle(th,cx+548,cy+44,"Solo sin equipo"))
        else:
            k.append(combo(th,cx+352,cy+44,170,"Tipo: Todos")); k.append(combo(th,cx+534,cy+44,170,"Planta: Todas"))
        tx=cx; ty=Y+148; tw=820; thh=H-148-24
        tc=card(f"ListView · Tabla de {title.lower()}",tx,ty,tw,thh,th); kk=tc["children"]
        cols=[("Código",16),("Ubicación",116),("Patch panel",336),("Puerto",446),("Equipo final",516)] if outlets else [("Nombre",16),("Tipo",236),("IP",350),("MAC",450),("Asignado a",590),("Roseta",750)]
        kk.append(rect("Header row",tx+1,ty+1,tw-2,36,fill=t["hover"],fop=0.5))
        for i,(c_,ox) in enumerate(cols):
            kk.append(text(c_,tx+ox,ty+10,12,t["text2"],600))
            if i==0: kk.append(glyph("",tx+ox+twidth(c_,12,SEG,600)+6,ty+13,9,t["text2"],"Glyph Sort"))
        kk.append(rect("Header divider",tx+1,ty+36,tw-2,1,fill=t["border"]))
        if empty:
            ex=tx+tw/2; ey=ty+200
            kk.append(rect("EmptyIconTile",ex-32,ey,64,64,fill=t["hover"],r=32)); kk.append(glyph("",ex-14,ey+18,28,t["text2"],"Glyph Search"))
            kk.append(text("Sin resultados",ex-150,ey+80,16,t["text"],600,w=300,align="CENTER"))
            msg=f"No hay rosetas que coincidan con «{q}»." if outlets else f"Ningún equipo coincide con «{q}»."
            kk.append(text(msg+" Revisa el texto o quita los filtros.",ex-200,ey+108,13,t["text2"],w=400,align="CENTER"))
            kk.append(button(th,ex-70,ey+150,"Limpiar búsqueda",link=full,w=140))
        else:
            rows=OUTLETS[:17] if outlets else ENDPOINTS[:17]
            selv="R-114" if outlets else "AP-P1-SalaReuniones-03"; hov="R-103" if outlets else "AP-P1-Pasillo-03"
            for i,o in enumerate(rows):
                ry=ty+37+i*40; idv=o["code"] if outlets else o["name"]; sel=idv==selv
                rowf=frame(f"ListViewItem · {idv}"+(" (seleccionado)" if sel else " (PointerOver)" if idv==hov else ""),tx+1,ry,tw-2,40,fill=t["accent"] if sel else (t["hover"] if idv==hov else None),fop=0.14 if sel else None)
                rk=rowf["children"]
                if sel: rk.append(rect("SelectionIndicator",tx+4,ry+12,3,16,fill=t["accent"],r=1.5))
                if outlets:
                    vals=[(o["code"],MONO,700),(o["loc"],SEG,400),(o["panel"],MONO,400),(str(o["port"]),MONO,400)]
                    for (v,f_,w_),(_,ox) in zip(vals,cols): rk.append(text(v,tx+ox,ry+11,13,t["text"],w_,f_))
                    if o["ep"]: rk.append(text(o["ep"],tx+516,ry+11,13,t["text"],400,MONO))
                    else:
                        pl,_=pill("Sin equipo",tx+516,ry+10,t["text2"],th,0.12); rk+=pl
                else:
                    rk.append(icon(o["kind"],tx+16,ry+12,16,t["text2"])); rk.append(text(o["name"],tx+40,ry+11,12,t["text"],700,MONO))
                    vals=[(KIND_LABEL[o["kind"]],SEG),(o["ip"],MONO),(o["mac"],MONO),(o["at"],SEG),(o["outlet"],MONO)]
                    for (v,f_),(_,ox) in zip(vals,cols[1:]): rk.append(text(v,tx+ox,ry+11,12 if f_==MONO else 13,t["text"],400,f_))
                rk.append(rect("Row divider",tx+12,ry+39,tw-24,1,fill=t["border"],fop=0.6))
                kk.append(rowf)
            kk.append(rect("ScrollBar thumb",tx+tw-6,ty+44,3,90 if outlets else 110,fill=t["text2"],r=1.5,op=0.6))
        k.append(tc)
        # Panel de detalle
        px_=cx+820+16; pw_=336; py=Y+148
        if empty:
            c=card("Panel de detalle · Sin selección",px_,py,pw_,120,th); c["children"]+= [text("Sin selección",px_+16,py+16,14,t["text"],600),text(("Selecciona una roseta" if outlets else "Selecciona un equipo")+" para ver su traza física y localizarlo en el rack.",px_+16,py+44,12,t["text2"],w=pw_-32)]
            k.append(c)
            c2=card("Estado vacío · Sin datos (variante)",px_,py+136,pw_,170,th); kk=c2["children"]
            kk.append(text("VARIANTE · SIN DATOS",px_+16,py+152,10,t["text2"],600))
            kk.append(icon("WallOutlet" if outlets else "Devices",px_+16,py+176,24,t["text2"]))
            kk.append(text("No hay rosetas documentadas" if outlets else "No hay equipos documentados",px_+50,py+178,14,t["text"],600))
            kk.append(text("Cuando el origen de datos no devuelve "+("rosetas" if outlets else "equipos")+", la tabla muestra este mensaje (sin botón de limpiar).",px_+16,py+212,12,t["text2"],w=pw_-32))
            k.append(c2)
        else:
            if outlets:
                o=next(o for o in OUTLETS if o["code"]=="R-114"); tr=resolve("PP-01",14); pt="PP-01 · Puerto 14"
                rows=[("Ubicación",o["loc"]),("Patch panel",f"{o['panel']} · Puerto {o['port']}"),("Switch","SW-Core-01 · Puerto 14"),("Equipo final",o["ep"]),("Rack","RACK-CPD-01")]
                ttl="Roseta R-114"; ic="WallOutlet"; target=SID[(th,"rack42sel")]
            else:
                e=next(e for e in ENDPOINTS if e["name"]=="AP-P1-SalaReuniones-03"); tr=resolve("PP-02",5); pt="PP-02 · Puerto 5"
                rows=[("Tipo",KIND_LABEL[e["kind"]]),("IP",e["ip"]),("MAC",e["mac"]),("Asignado a",e["at"]),("Roseta",e["outlet"])]
                ttl=e["name"]; ic=e["kind"]; target=SID[(th,"rack42")]
            c=card(f"Panel de detalle · {ttl}",px_,py,pw_,H-148-24,th); kk=c["children"]
            kk.append(rect("IconTile",px_+16,py+16,40,40,fill=t["accent"],fop=0.14,r=6)); kk.append(icon(ic,px_+26,py+26,20,t["accent"]))
            kk.append(text(ttl,px_+68,py+16,14 if len(ttl)>14 else 16,t["text"],700,MONO)); kk.append(text(rows[0][1] if outlets else "Punto de Acceso",px_+68,py+40,12,t["text2"]))
            kk.append(rect("Divider",px_+16,py+72,pw_-32,1,fill=t["border"]))
            kk+=kv(th,px_+16,py+86,rows[1:] if outlets else rows[1:],col2=100)
            yy=py+86+len(rows[1:])*24+10
            kk.append(tooltip(th,px_+16,yy,tr,pt,w=pw_-32,embedded=True))
            kk.append(button(th,px_+16,py+H-148-24-48,"Ver en RACK-CPD-01",primary=True,link=target,glyph_ch="",w=pw_-32))
            k.append(c)
    return s
