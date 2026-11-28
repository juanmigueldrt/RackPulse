# Registro global de pantallas, IDs de prototipo y navegación (sidebar)
OLD=["racks","rack42","rack42sel","rack24","rack24sel","outlets","outlets_empty","endpoints","endpoints_empty"]
NEW=["loc_map","loc_floor","rack_floor","rack_editor","rack_editor_back","net_vlan","net_vlan_modal","net_wlan","net_assign",
     "res_devices","res_ports","activity","lib","lib_modal","projects","project_detail","users","users_modal","settings","settings_io","billing","billing_client","loc_cable"]
ALL=OLD+NEW
SID={(th,k):f"9:{i*1000+j}" for i,th in enumerate(["dark","light"]) for j,k in enumerate(ALL)}
NAV={"locales":"loc_map","racks":"racks","outlets":"outlets","endpoints":"endpoints","redes":"net_vlan","lan":"net_vlan","wlan":"net_wlan",
     "recursos":"res_devices","actividad":"activity","libreria":"lib","proyectos":"projects","usuarios":"users","config":"settings","pagos":"billing"}
ACTIVE={"loc_cable":"locales","loc_map":"locales","loc_floor":"locales","rack_floor":"racks","rack_editor":"racks","rack_editor_back":"racks",
        "net_vlan":"lan","net_vlan_modal":"lan","net_wlan":"wlan","net_assign":"wlan","res_devices":"recursos","res_ports":"recursos",
        "activity":"actividad","lib":"libreria","lib_modal":"libreria","projects":"proyectos","project_detail":"proyectos",
        "users":"usuarios","users_modal":"usuarios","settings":"config","settings_io":"config","billing":"pagos","billing_client":"pagos"}
def other(th): return "light" if th=="dark" else "dark"
def nav_links(th,key):
    d={k:SID[(th,v)] for k,v in NAV.items()}; d["theme"]=SID[(other(th),key)]; return d
