# Replica fiel de MockDataSeed / MockTraceResolver / MockNetworkDataService (M1)
Areas=[("Planta 0 - Entrada","IpCamera","CAM-Entrada"),("Planta 0 - Recepción","Pc","PC-REC"),("Planta 0 - Almacén","Printer","PRN-P0-Almacen"),("Planta 1 - Sala Reuniones","AccessPoint","AP-P1-SalaReuniones"),("Planta 1 - Pasillo","AccessPoint","AP-P1-Pasillo"),("Planta 1 - Recepción","Pc","PC-P1-REC"),("Planta 1 - Cuarto técnico",None,""),("Planta 2 - Administración","Pc","PC-ADM"),("Planta 2 - Contabilidad","Pc","PC-CON"),("Planta 2 - Dirección",None,""),("Planta 2 - Sala de impresión","Printer","PRN-P2-Color"),("Planta 2 - Pasillo","AccessPoint","AP-P2-Pasillo")]
People=["Marta Sánchez","Javier Ortega","Lucía Ramírez","Hugo Medina","Elena Vidal","Pablo Ibáñez","Carmen Lozano","Iván Ruiz","Sara Benítez","Álvaro Castro","Nuria Peña","Diego Molina"]
KIND_LABEL={"Pc":"PC","AccessPoint":"Punto de Acceso","IpCamera":"Cámara IP","Printer":"Impresora","Other":"Otro"}
SUB={"AccessPoint":10,"IpCamera":30}

def active(name,kind,model,pos,rj,sfp,poe):
    ports=[]
    for n in range(1,rj+1):
        row=1 if kind=="Switch" and n%2==0 else 0
        c=(n-1)//2 if kind=="Switch" else n-1
        ports.append(dict(n=n,medium="Rj45",speed="1GbE",poe=poe,row=row,col=c))
    for i in range(sfp):
        n=rj+1+i; c=rj//2+i if kind=="Switch" else n-1
        ports.append(dict(n=n,medium="SfpPlus",speed="10GbE SFP+",poe=False,row=0,col=c))
    return dict(name=name,kind=kind,model=model,pos=pos,h=1,ports=ports)
def panel(name,model,pos,h,count):
    ports=[]
    for n in range(1,count+1):
        s=h==2 and n>24
        ports.append(dict(n=n,medium="Rj45",speed=None,poe=False,row=1 if s else 0,col=n-25 if s else n-1))
    return dict(name=name,kind="PatchPanel",model=model,pos=pos,h=h,ports=ports)

RACKS=[
 dict(name="RACK-CPD-01",loc="Planta 0 - CPD",H=42,devices=[
  active("RT-Edge-01","Router","Router 8 RJ45 + 2 SFP+",42,8,2,False),
  active("SW-Core-01","Switch","Switch 48 PoE + 4 SFP+",38,48,4,True),
  active("SW-Core-02","Switch","Switch 48 + 4 SFP+",37,48,4,False),
  panel("PP-01","Patch Panel Cat6 24p",35,1,24),
  panel("PP-02","Patch Panel Cat6 24p",34,1,24),
  active("SW-Access-01","Switch","Switch 24 PoE + 2 SFP+",32,24,2,True),
  panel("PP-03","Patch Panel Cat6 48p 2U",29,2,48)]),
 dict(name="RACK-P1-01",loc="Planta 1 - Cuarto técnico",H=24,devices=[
  active("RT-P1-01","Router","Router 8 RJ45 + 2 SFP+",24,8,2,False),
  active("SW-P1-01","Switch","Switch 24 PoE + 2 SFP+",20,24,2,True),
  panel("PP-P1-01","Patch Panel Cat6 24p",18,1,24)])]
DEV={d["name"]:(r,d) for r in RACKS for d in r["devices"]}
cords={}
def link(a,pa,b,pb): cords[(a,pa)]=(b,pb); cords[(b,pb)]=(a,pa)
for p in range(1,25): link("SW-Core-01",p,"PP-01",p)
for p in range(25,37):
    if p!=29: link("SW-Core-01",p,"PP-02",p-24)
for p in range(1,25): link("SW-Core-02",p,"PP-03",p)
for p in range(25,35): link("SW-Core-02",p,"PP-02",p-12)
for p in range(1,17): link("SW-Access-01",p,"PP-03",p+24)
link("SW-Core-01",49,"SW-Core-02",49); link("SW-Core-01",50,"SW-Access-01",25)
link("SW-Core-02",50,"SW-Access-01",26); link("SW-Core-01",51,"RT-Edge-01",9)
for p in range(1,17): link("SW-P1-01",p,"PP-P1-01",p)
link("SW-P1-01",25,"RT-P1-01",9)
DISABLED={("SW-Core-02",47),("SW-Core-02",48)}

OUTLETS=[];ENDPOINTS=[];outlet_by_pp={};ep_by_outlet={}
nc={};hc={};k=0
for pn,cnt in [("PP-01",23),("PP-02",23),("PP-03",40),("PP-P1-01",20)]:
    for n in range(1,cnt+1):
        k+=1;code=f"R-{100+k}";loc,kind,pre=Areas[(k-1)%12]
        o=dict(code=code,loc=loc,panel=pn,port=n,ep=None);OUTLETS.append(o);outlet_by_pp[(pn,n)]=o
        if kind is None or k==20: continue
        c=nc.get(pre,0)+1;nc[pre]=c
        name=f"{pre}-{c:03d}" if kind=="Pc" else f"{pre}-{c:02d}"
        s=SUB.get(kind,20);h=hc.get(s,10)+1;hc[s]=h
        i=len(ENDPOINTS)+1;mac=f"02:4E:4D:00:{(i>>8)&255:02X}:{i&255:02X}"
        if kind=="Pc": at=f"Recepción · Puesto {c}" if "Recepción" in loc else People[i%12]
        elif kind=="IpCamera": at="Seguridad"
        else: at="Uso compartido"
        e=dict(name=name,kind=kind,ip=f"10.1.{s}.{h}",mac=mac,at=at,outlet=code,loc=loc)
        ENDPOINTS.append(e);o["ep"]=name;ep_by_outlet[code]=e
OUTLETS.sort(key=lambda o:o["code"]);ENDPOINTS.sort(key=lambda e:e["name"])

def ispanel(d): return DEV[d][1]["kind"]=="PatchPanel"
def port(d,n): return next(p for p in DEV[d][1]["ports"] if p["n"]==n)
def vlan(d,n):
    p=port(d,n)
    if p["medium"]!="Rj45" or ispanel(d) or (d,n) not in cords: return None
    pd,pnn=cords[(d,n)]
    if not ispanel(pd): return None
    o=outlet_by_pp.get((pd,pnn)); e=ep_by_outlet.get(o["code"]) if o else None
    k=e["kind"] if e else None
    return "VLAN 10" if k=="AccessPoint" else "VLAN 30" if k=="IpCamera" else "VLAN 20"
def rackhop(d,n):
    p=port(d,n);det=[]
    if p["speed"]: det.append(p["speed"])
    v=vlan(d,n)
    if v: det.append(v)
    if p["poe"]: det.append("PoE")
    return dict(kind="RackDevice",dev_kind=DEV[d][1]["kind"],title=f"{d} · Puerto {n}",sub=f"U{DEV[d][1]['pos']}",det=det)
def panelhop(d,n,patched): return dict(kind="PatchPanel",title=f"{d} · Puerto {n}",sub="Latiguillo" if patched else "Sin latiguillo",det=[])
def outlethop(o): return dict(kind="WallOutlet",title=f"Roseta {o['code']}",sub=o["loc"],det=[])
def ephop(e): return dict(kind="Endpoint",ep_kind=e["kind"],title=e["name"],sub=KIND_LABEL[e["kind"]],det=[f"IP {e['ip']}",f"MAC {e['mac']}",e["at"]])
def resolve(d,n):
    if (d,n) not in cords:
        if ispanel(d) and (d,n) in outlet_by_pp:
            o=outlet_by_pp[(d,n)];hops=[panelhop(d,n,False),outlethop(o)]
            if o["code"] in ep_by_outlet: hops.append(ephop(ep_by_outlet[o["code"]]))
            return dict(hops=hops,c="MissingPatchCord",warn="Sin latiguillo hacia switch")
        return dict(hops=[panelhop(d,n,False) if ispanel(d) else rackhop(d,n)],c="Free",warn=None)
    pd,pn=cords[(d,n)]
    if not ispanel(d) and not ispanel(pd):
        return dict(hops=[rackhop(d,n),rackhop(pd,pn)],c="Complete",warn=None,uplink=True)
    rp=(pd,pn) if ispanel(d) else (d,n); pp=(d,n) if ispanel(d) else (pd,pn)
    chain=[rackhop(*rp),panelhop(*pp,True)]
    if pp not in outlet_by_pp: return dict(hops=chain,c="NoWallOutlet",warn="Puerto de patch panel sin roseta")
    o=outlet_by_pp[pp];chain.append(outlethop(o))
    if o["code"] not in ep_by_outlet: return dict(hops=chain,c="NoEndpoint",warn="Roseta sin equipo conectado")
    chain.append(ephop(ep_by_outlet[o["code"]]));return dict(hops=chain,c="Complete",warn=None)
def state(d,n):
    if (d,n) in DISABLED: return "disabled"
    c=resolve(d,n)["c"]
    return "up" if c=="Complete" else "free" if c=="Free" else "down"
for r in RACKS:
    used=tot=0
    for d in r["devices"]:
        for p in d["ports"]:
            p["state"]=state(d["name"],p["n"]); tot+=1; used+=p["state"]!="free"
    r["used"]=used;r["total"]=tot
if __name__=="__main__":
    for r in RACKS:
        print(r["name"],len(r["devices"]),r["used"],r["total"],round(r["used"]*100/r["total"]))
        for d in r["devices"]:
            from collections import Counter; print(" ",d["name"],Counter(p["state"] for p in d["ports"]))
    for c in [("SW-Core-01",14),("PP-02",5),("SW-Core-01",24),("SW-Core-01",20),("SW-Core-01",29),("SW-Core-01",49),("SW-P1-01",25),("PP-P1-01",17)]:
        print(c,resolve(*c))
