"use strict";
const $ = id => document.getElementById(id);
const views = {
  inbox:{title:"Bandeja de casos",description:"Busca en el lote actual de hasta ocho personajes. Abre el historial económico para gestionar un caso.",label:""},
  economy:{title:"Historial económico",description:"Intercambios y bazar por personaje. Los totales cubren solo esta página. Las señales requieren revisión manual.",label:"Identificador de personaje",page:true,path:id=>"/api/economy/"+id},
  investigation:{title:"Investigar personaje",description:"Revisa un inventario y los últimos comandos administrativos de la cuenta. Las señales requieren verificación manual.",label:"Identificador de personaje",inventory:true,path:id=>"/api/investigations/"+id},
  reviews:{title:"Revisión de permisos",description:"Las propuestas requieren otro revisor. No cambian permisos del juego. Últimas 100 solicitudes de las últimas 24 horas. Las pendientes vencen en 30 minutos.",label:"Identificador de cuenta",path:id=>"/api/reviews/"+id},
  server:{title:"Estado del servidor",description:"Cuentas conectadas por canal y memoria del Master en la última muestra.",label:""},
  account: {title:"Consultar cuenta", description:"Busca una cuenta por identificador o nombre exacto.", label:"Identificador de cuenta", path:id=>"/api/accounts/"+id},
  characters: {title:"Personajes de cuenta", description:"Lista los personajes persistidos asociados a una cuenta.", label:"Identificador de cuenta", path:id=>"/api/accounts/"+id+"/characters", page:true},
  character: {title:"Consultar personaje", description:"Revisa los datos básicos y niveles de un personaje.", label:"Identificador de personaje", path:id=>"/api/characters/"+id},
  inventory: {title:"Consultar inventario", description:"Consulta objetos persistidos por personaje y tipo de inventario.", label:"Identificador de personaje", path:id=>"/api/characters/"+id+"/inventory", page:true, inventory:true},
  audit: {title:"Auditoría de comandos", description:"Consulta los resultados de comandos administrativos asociados a una cuenta.", label:"Identificador de cuenta", path:id=>"/api/accounts/"+id+"/command-audit", page:true}
};
const types = [["Equipment","Equipo"],["Main","Principal"],["Etc","Otros"],["Miniland","Miniland"],["Specialist","Especialista"],["Costume","Disfraces"],["Wear","Equipado"],["Bazaar","Bazar"],["Warehouse","Almacén"],["FamilyWareHouse","Almacén familiar"],["PetWarehouse","Almacén mascota"],["Raid","Raid"]];
for(let i=0;i<10;i++) types.push([["First","Second","Third","Fourth","Fifth","Sixth","Seventh","Eighth","Ninth","Tenth"][i]+"PartnerInventory","Compañero "+(i+1)]);
for(const [value,label] of types){const option=document.createElement("option");option.value=value;option.textContent=label;$("inventory-type").append(option);}
$("inventory-type").value="Main";
const labels={group:"Grupo",channel:"Canal",online:"Conectadas",capacity:"Límite",accountId:"Cuenta",characterId:"Personaje",name:"Nombre",authority:"Autoridad",level:"Nivel",jobLevel:"Profesión",heroLevel:"Héroe",id:"Instancia",type:"Tipo",slot:"Ranura",itemVNum:"Objeto",amount:"Cantidad",auditId:"Auditoría",occurredAtUtc:"Fecha UTC",outcome:"Resultado"};
let view="account",page=0,lastQuery=null,busy=false,sessionGeneration=0,queryGeneration=0;
let controller=null;
function status(id,message,error=false){const element=$(id);element.textContent=message;element.classList.toggle("error",error);}
let expiry;
function clearResult(){clearCase();resetReview();clearTimeout(expiry);clearInventory();queryGeneration++;controller?.abort();controller=null;busy=false;lastQuery=null;$("result").hidden=true;$("table-head").replaceChildren();$("table-body").replaceChildren();$("query-form").querySelector("button").disabled=false;$("next").disabled=true;$("previous").disabled=true;}
let staffId=null;
function showSession(session){staffId=session.accountId;searchMode();eraseHistory();sessionGeneration++;clearResult();$("login").hidden=true;$("console").hidden=false;$("logout").hidden=false;$("session-label").hidden=false;$("session-label").textContent="Cuenta "+session.accountId;$("login-key").value="";status("login-status","");}
function hideSession(message=""){staffId=null;resetCatalog();eraseHistory();sessionGeneration++;selectView("account");$("session-label").textContent="";$("login-id").value="";$("login").hidden=false;$("console").hidden=true;$("logout").hidden=true;$("session-label").hidden=true;$("login-key").value="";status("login-status",message,!!message);}
async function request(path,options={}){const response=await fetch(path,{credentials:"same-origin",cache:"no-store",...options});let data=null;if(response.headers.get("content-type")?.includes("application/json")) data=await response.json();return {response,data};}
function mutation(body){return {method:"POST",headers:{"Content-Type":"application/json","X-NosGM-Request":"management"},body:JSON.stringify(body)};}
async function checkSession(){const generation=sessionGeneration;try{const {response,data}=await request("/api/session");if(generation!==sessionGeneration)return;if(response.ok&&data){showSession(data);}else if(!$("console").hidden){hideSession("La sesión ha caducado. Inicia sesión nuevamente.");}}catch{if(generation===sessionGeneration)hideSession("El servicio no está disponible.");}}
$("login-form").addEventListener("submit",async event=>{
  event.preventDefault();const button=event.currentTarget.querySelector("button");button.disabled=true;status("login-status","Verificando acceso…");
  const accountId=$("login-id").value.trim(),key=$("login-key").value;$("login-key").value="";
  try{const {response,data}=await request("/api/session/login",mutation({accountId,key}));if(response.ok&&data)showSession(data);else status("login-status",response.status===429?"Demasiados intentos. Espera un minuto.":"No se pudo iniciar sesión.",true);}
  catch{status("login-status","El servicio no está disponible.",true);}finally{button.disabled=false;}
});
$("logout").addEventListener("click",async()=>{const button=$("logout");button.disabled=true;try{const {response}=await request("/api/session/logout",mutation({}));if(response.ok||response.status===401)hideSession();else status("query-status","No se pudo cerrar la sesión; inténtalo nuevamente.",true);}catch{status("query-status","No se pudo cerrar la sesión; inténtalo nuevamente.",true);}finally{button.disabled=false;}});
let inventoryRows=[];
const catalog=new Map();
let catalogVersion=0;
const pictures=new Map();
let imageVersion=0;
function refreshSlots(){
  if(view==="inventory"&&inventoryRows.length)filterInventory();
}
function clearPictures(){
  imageVersion++;
  for(const bitmap of pictures.values())bitmap.close();
  pictures.clear();
  $("pictures").value="";
  $("image-status").textContent="";
}
function clearLabels(){
  catalogVersion++;
  catalog.clear();
  $("catalog").value="";
  $("catalog-status").textContent="Solo durante esta sesión. El último nombre importado para cada VNum tiene prioridad.";
}
function resetCatalog(){
  clearLabels();
  clearPictures();
}
$("forget-labels").onclick=()=>{resetCatalog();refreshSlots();};
function parseDat(definitions,translations){
  const labels=new Map(),rows=[];
  for(const line of translations.split(/[\r\n]+/)){
    const match=/^(zts\d+e)\t(.+)$/.exec(line);
    if(match)labels.set(match[1],match[2].trim());
  }
  for(const [,id,key] of definitions.matchAll(/(?:^|[\r\n])\t?VNUM\t(\d+)[^\r\n]*[\r\n]+\t?NAME\t(zts\d+e)/g)){
    const name=labels.get(key);
    if(name&&name.length<=80&&!/[\x00-\x1f\u202a-\u202e\u2066-\u2069]/.test(name))
      rows.push({vnum:Number(id),name});
  }
  return rows;
}
async function catalogRows(files){
  if(files.length===2){
    const dat=files.find(f=>/\.dat$/i.test(f.name)),txt=files.find(f=>/\.txt$/i.test(f.name));
    if(!dat||!txt||dat.size>8000000||txt.size>8000000)throw Error();
    const bytes=await txt.arrayBuffer();
    let labels;
    try{labels=new TextDecoder("utf-8",{fatal:true}).decode(bytes);}
    catch{labels=new TextDecoder("windows-1252").decode(bytes);}
    return parseDat(await dat.text(),labels);
  }
  if(files.length!==1||files[0].size>8000000)throw Error();
  const data=JSON.parse(await files[0].text());
  if(!Array.isArray(data)||data.length>32768)throw Error();
  return data.map(entry=>({
    vnum:entry.vnum??entry.itemVNum??entry.vNum??entry.VNum,
    name:entry.name??entry.Name,icon:entry.icon??""
  }));
}
$("catalog").addEventListener("change",async event=>{
  const files=Array.from(event.target.files);
  if(!files.length)return;
  event.target.value="";
  const version=++catalogVersion;
  try{
    const rows=await catalogRows(files);
    if(version!==catalogVersion)return;
    const next=new Map();
    if(!rows.length||rows.length>32768)throw Error();
    for(const {vnum,name,icon=""} of rows){
      if(!Number.isInteger(vnum)||vnum<0||vnum>32767||next.has(String(vnum))||
        typeof name!=="string"||!name.trim()||name.length>80||typeof icon!=="string"||icon.length>12||
        /[\x00-\x1f\u202a-\u202e\u2066-\u2069]/.test(name+icon))throw Error();
      next.set(String(vnum),{name:name.trim(),icon});
    }
    for(const [id,item] of next)catalog.set(id,item);
    $("catalog-status").textContent="Catálogo local · "+catalog.size+" objetos · "+rows.length+" entradas importadas";
    refreshSlots();
  }catch{
    if(version===catalogVersion)$("catalog-status").textContent="Revisa el JSON o selecciona Item.dat y el TXT de objetos juntos. Se conserva el catálogo anterior.";
  }
});
$("save-labels").onclick=()=>{
  if(!catalog.size)return;
  const rows=Array.from(catalog,([id,{name,icon}])=>({vnum:Number(id),name,icon}));
  const url=URL.createObjectURL(new Blob([JSON.stringify(rows)],{type:"application/json"}));
  const link=document.createElement("a");
  link.href=url;link.download="NosGM-catalogo.json";link.click();
  setTimeout(()=>URL.revokeObjectURL(url),1000);
};
$("pictures").onchange=async event=>{
  const files=Array.from(event.target.files);
  if(!files.length)return;
  event.target.value="";
  if(files.length>256||files.reduce((n,f)=>n+f.size,0)>16777216){
    $("image-status").textContent="Máximo 256 PNG y 16 MiB por lote.";return;
  }
  clearPictures();
  const version=imageVersion;
  for(const file of files){
    if(version!==imageVersion)return;
    const match=/^(0|[1-9]\d{0,4})\.png$/i.exec(file.name);
    if(!match||Number(match[1])>32767||file.size>262144||file.size<33||pictures.has(match[1]))continue;
    try{
      const header=new DataView(await file.slice(0,24).arrayBuffer());
      if(header.getUint32(0)!==0x89504e47||header.getUint32(4)!==0x0d0a1a0a||
          header.getUint32(12)!==0x49484452||header.getUint32(16)>256||header.getUint32(20)>256)continue;
      const bitmap=await createImageBitmap(file);
      if(version!==imageVersion||bitmap.width>256||bitmap.height>256){bitmap.close();continue;}
      pictures.set(match[1],bitmap);
    }catch{ /* A bad image cannot invalidate other local icons. */ }
  }
  if(version!==imageVersion)return;
  $("image-status").textContent=pictures.size+" de "+files.length+" iconos cargados";
  refreshSlots();
};
const fieldLabels={
  Class:"Clase",Gender:"Sexo",Faction:"Facción",Gold:"Oro",GoldBank:"Banco",Hp:"HP",Mp:"MP",
  MapId:"Mapa",MapX:"Coordenada X",MapY:"Coordenada Y",Reputation:"Reputación",Dignity:"Dignidad",
  LevelXp:"Experiencia",JobLevelXp:"Exp. de profesión",HeroXp:"Exp. de héroe",ItemName:"Nombre en SQL",
  Rare:"Rareza",Upgrade:"Mejora",ShellRarity:"Rareza de concha",RuneAmount:"Runas",
  DurabilityPoint:"Durabilidad",SpLevel:"Nivel de SP",SpStoneUpgrade:"Perfección de SP",FairyLevel:"Nivel de hada",
  FireResistance:"Fuego",WaterResistance:"Agua",LightResistance:"Luz",DarkResistance:"Tinieblas",
  DamageMinimum:"Daño mínimo",DamageMaximum:"Daño máximo"
};
const options19={Class:["Aventurero","Espadachín","Arquero","Mago","Artista marcial"],Gender:["Masculino","Femenino"],Faction:["Sin facción","Ángel","Demonio"]};
function addFields(grid,fields){
  for(const [key,label] of Object.entries(fieldLabels)){
    const value=fields[key];
    if(value==null)continue;
    tile(grid,label,options19[key]?.[value]??value);
  }
}
function detailFailure(code){
  return code===403?"Tu perfil no permite esta lectura.":code===429?"Espera antes de repetir la consulta.":
    "Detalles no disponibles. Verifica la copia de pruebas y Permisos19.txt.";
}
function sheetButton(parent,row){
  const button=document.createElement("button"),more=document.createElement("div");
  button.type="button";button.className="secondary";button.textContent="Ver ficha avanzada";
  parent.append(button,more);
  button.onclick=async()=>{
    button.disabled=true;
    const generation=queryGeneration;
    try{
      const {response,data}=await request("/api/characters/"+encodeURIComponent(row.characterId)+"/sheet",{signal:controller.signal});
      if(generation!==queryGeneration||!parent.contains(button))return;
      if(response.status===401)return hideSession("Sesión vencida.");
      if(!response.ok||!data?.data?.fields){more.textContent=detailFailure(response.status);return;}
      if(data.data.accountId!==row.accountId||data.data.characterId!==row.characterId){
        clearResult();status("query-status","La ficha cambió. Consulta otra vez.",true);return;
      }
      more.className="tiles";more.replaceChildren();addFields(more,data.data.fields);
      button.hidden=true;
    }catch{if(generation===queryGeneration)more.textContent="No se pudo cargar la ficha.";}
    finally{button.disabled=false;}
  };
}
function itemCard(item){
  const id=String(item.itemVNum),entry=catalog.get(id),fields=item.fields||{};
  const dbName=fields.ItemName;
  const name=entry?.name||(dbName&&!/^zts\d+e$/i.test(dbName)?dbName:"");
  const caption="Ranura "+item.slot+" · ×"+item.amount;
  const detail=(name?name+" · ":"")+"#"+id;
  const parent=document.createElement("div"),button=document.createElement("button");
  const slot=document.createElement("small"),text=document.createElement("strong"),badge=document.createElement("span");
  button.type="button";button.className="slot-card";
  slot.textContent=caption;text.textContent=detail;
  const bitmap=pictures.get(id);
  if(bitmap){
    const canvas=document.createElement("canvas");
    canvas.width=canvas.height=48;
    const scale=48/Math.max(bitmap.width,bitmap.height),w=scale*bitmap.width,h=scale*bitmap.height;
    canvas.getContext("2d").drawImage(bitmap,(48-w)/2,(48-h)/2,w,h);button.append(canvas);
  }else{
    const glyph=document.createElement("span");
    glyph.className="glyph";glyph.textContent=entry?.icon||"◇";button.append(glyph);
  }
  const rare=fields.Rare;
  if(rare!=null)button.dataset.tier=Number(rare)>=7?"high":Number(rare)>=4?"mid":"base";
  badge.textContent=[rare==null?"":"R "+rare,fields.Upgrade==null?"":"+"+fields.Upgrade].filter(Boolean).join(" · ");
  button.append(text,slot,badge);
  button.title=[detail,caption,badge.textContent,"Ver detalles"].filter(Boolean).join(" · ");
  button.onclick=()=>{
    const dialog=$("object-dialog"),grid=$("object-grid");
    $("object-name").textContent=detail;
    grid.replaceChildren();
    tile(grid,"Ranura",item.slot);tile(grid,"Cantidad",item.amount);tile(grid,"Instancia",item.id??"—");
    addFields(grid,fields);
    $("object-hint").textContent=item.fields?"Valores registrados en SQL. El nombre local puede diferir.":"Pulsa «Cargar atributos SQL» para ver rareza, mejoras y resistencias.";
    dialog.showModal();
  };
  parent.append(button);$("slots").append(parent);
}
function closeItem(){
  $("object-dialog").close();
  $("object-grid").replaceChildren();$("object-name").textContent="";$("object-hint").textContent="";
}
$("close-object").onclick=closeItem;
$("object-dialog").oncancel=closeItem;
$("load-fields").onclick=()=>{
  if(!busy&&lastQuery?.view==="inventory"){
    lastQuery={...lastQuery,details:true};
    runQuery();
  }
};
function tile(parent,title,detail){
  const card=document.createElement("div"),caption=document.createElement("small"),value=document.createElement("strong");
  caption.textContent=title;
  value.textContent=detail;
  card.append(caption,value);
  parent.append(card);
}
function showSheet(row){
  const parent=$("sheet");
  parent.hidden=false;
  parent.replaceChildren();
  const grid=document.createElement("div");
  grid.className="tiles";
  for(const key of ["name","characterId","accountId","level","jobLevel","heroLevel"])tile(grid,labels[key],row[key]??"—");
  parent.append(grid);
  sheetButton(parent,row);
}
function searchMode(){
  const allowed=view==="account"||view==="character";
  $("search-mode").hidden=!allowed;
  const byName=allowed&&$("lookup").value==="name";
  const field=$("target-id");
  field.pattern=byName?".{1,64}":"[0-9]+";
  field.inputMode=byName?"text":"numeric";
  field.maxLength=byName?64:19;
  field.placeholder=byName?"Nombre completo":"Ej. 101";
  $("target-label").textContent=byName?"Nombre exacto":views[view].label;
  field.value="";
}
$("lookup").addEventListener("change",()=>{clearResult();searchMode();});

const filters=$("item-filters");
function clearInventory(){
  closeItem();
  inventoryRows=[];
  $("slots").replaceChildren();
  $("sheet").hidden=true;
  $("sheet").replaceChildren();
  $("item-tools").hidden=true;
  $("item-summary").textContent="";
  $("item-context").textContent="";
  $("result-count").textContent="";
  filters.reset();
}
function filterInventory(){
  const values=new FormData(filters);
  const vnum=values.get("vnum").trim(),slot=values.get("slot").trim();
  const minimum=Number(values.get("minimum"));
  const rows=inventoryRows.filter(item=>
    (!vnum||String(item.itemVNum)===vnum)&&(!slot||String(item.slot)===slot)&&
    (!values.get("minimum")||Number(item.amount)>=minimum));
  const order=values.get("order");
  rows.sort((a,b)=>(order==="amount"?b.amount-a.amount:order==="vnum"?a.itemVNum-b.itemVNum:0)||a.slot-b.slot);
  renderRows(rows.map(({fields,...base})=>base));
  $("result-count").textContent=rows.length+" de "+inventoryRows.length+" filas";
  const units=rows.reduce((sum,item)=>sum+Number(item.amount),0);
  const distinct=new Set(rows.map(item=>item.itemVNum)).size;
  $("item-summary").textContent=units+(units===1?" unidad":" unidades")+" · "+distinct+" VNum "+(distinct===1?"distinto":"distintos")+" en las filas visibles";
  $("slots").replaceChildren();
  for(const item of rows)itemCard(item);
  if(!rows.length&&inventoryRows.length)$("table-body").querySelector("td").textContent="Sin coincidencias en esta página.";
}
filters.addEventListener("input",filterInventory);
filters.addEventListener("submit",event=>event.preventDefault());
$("reset-items").addEventListener("click",()=>{filters.reset();filterInventory();});
let batch=0,inboxRows=[];
const caseFilters=$("case-filters");
const isClosed=r=>["Resolved","Dismissed"].includes(r.action);
const idle=r=>!isClosed(r)&&Date.now()-Date.parse(r.utc)>=48*3600000;
let summaryController;
function resetSummary(){
  summaryController?.abort();
  $("metrics").replaceChildren();
  $("summary-status").textContent="";
  $("consolidate").disabled=false;
}
$("consolidate").onclick=async()=>{
  resetSummary();
  summaryController=new AbortController();
  const {signal}=summaryController;
  $("consolidate").disabled=true;
  try{
    const cases=new Map();
    let more=true,count=0;
    while(more&&count<10){
      $("summary-status").textContent="Verificando lote "+(count+1)+"…";
      const {response,data}=await request("/api/cases/"+count,{signal});
      if(signal.aborted)return;
      if(response.status===401)return hideSession("Sesión vencida.");
      if(!response.ok)throw Error();
      for(const r of data.items)cases.set([r.characterId,r.kind,r.operationId].join("/"),r);
      count++;more=data.hasMore;
    }
    const all=[...cases.values()],active=all.filter(r=>!isClosed(r));
    for(const [label,value] of [["Activos",active.length],["Prioridad alta",active.filter(r=>r.priority==="High").length],
      ["Sin asignar",active.filter(r=>!r.assignee).length],["Sin actividad ≥ 48 h",active.filter(idle).length],
      ["Cerrados",all.length-active.length]]){
      const card=document.createElement("article"),number=document.createElement("strong");
      if(label.startsWith("Sin actividad")&&value)card.className="idle";
      number.textContent=value;card.append(label,number);$("metrics").append(card);
    }
    $("summary-status").textContent=(more?"Resumen parcial":"Resumen autorizado")+" · "+count+" lotes · "+new Date().toLocaleTimeString("es-DO")+" · Sin filtros";
  }catch{if(!signal.aborted)$("summary-status").textContent="No se pudo completar el resumen.";}
  finally{if(!signal.aborted)$("consolidate").disabled=false;}
};
function emptyInbox(){
  resetSummary();
  inboxRows=[];
  $("inbox-rows").replaceChildren();
  $("case-stats").textContent=$("batch-label").textContent="";
  $("batch-prev").disabled=$("batch-next").disabled=true;
}
function filterCases(){
  const f=new FormData(caseFilters),search=f.get("search").trim().toLowerCase();
  const closed=r=>["Resolved","Dismissed"].includes(r.action);
  const rows=inboxRows.filter(r=>{
    const states={stale:idle(r),active:!closed(r),free:!closed(r)&&!r.assignee,mine:!closed(r)&&r.assignee===staffId,closed:closed(r)};
    return (!f.get("state")||states[f.get("state")])&&(!f.get("priority")||r.priority===f.get("priority"))&&
      (!f.get("date")||r.utc.startsWith(f.get("date")))&&
      [r.characterId,r.operationId,r.assignee].some(v=>String(v??"").toLowerCase().includes(search));
  }).sort((a,b)=>Number(closed(a))-Number(closed(b))||Number(b.priority==="High")-Number(a.priority==="High")||b.utc.localeCompare(a.utc));
  const done=rows.filter(closed).length;
  $("case-stats").textContent=rows.length+" coincidencias · "+(rows.length-done)+" activos · "+done+" cerrados · "+
    rows.filter(r=>!closed(r)&&!r.assignee).length+" sin asignar";
  $("inbox-rows").replaceChildren();
  for(const row of rows){
    const card=document.createElement("article"),info=document.createElement("div"),detail=document.createElement("small");
    const state=closed(row)?"Cerrado":row.assignee?"Responsable "+row.assignee:"Sin asignar";
    info.textContent="Personaje "+row.characterId+" · "+(row.priority==="High"?"Alta":"Normal")+" · "+state;
    detail.textContent=row.utc.slice(0,19).replace("T"," ")+" UTC · "+row.operationId;
    if(idle(row)){card.className="idle";detail.textContent="Sin actividad ≥ 48 h · "+detail.textContent;}
    info.append(detail);
    const button=document.createElement("button");button.className="secondary";button.textContent="Ver casos";
    button.onclick=()=>openRelated({view:"economy",target:row.characterId,type:"Main",size:25,page:0});
    card.append(info,button);$("inbox-rows").append(card);
  }
}
async function loadInbox(index){
  clearResult();emptyInbox();
  const generation=queryGeneration;
  controller=new AbortController();
  status("query-status","Comprobando permisos…");
  try{
    const {response,data}=await request("/api/cases/"+index,{signal:controller.signal});
    if(generation!==queryGeneration)return;
    if(response.status===401)return hideSession("Sesión vencida.");
    if(!response.ok)throw Error();
    batch=index;inboxRows=data.items;
    $("batch-label").textContent="Lote "+(batch+1);
    $("batch-prev").disabled=batch===0;$("batch-next").disabled=!data.hasMore;
    filterCases();status("query-status","Solo se muestran casos autorizados.");
  }catch{if(generation===queryGeneration)status("query-status","Bandeja no disponible.",true);}
}
caseFilters.oninput=filterCases;
caseFilters.onsubmit=e=>e.preventDefault();
$("batch-prev").onclick=()=>loadInbox(batch-1);
$("batch-next").onclick=()=>loadInbox(batch+1);
$("case-reload").onclick=()=>loadInbox(batch);
const trail=[];
function selectView(key,linked=false){
  if(!linked)trail.length=0;
  const prior=trail.at(-1);
  $("trail").hidden=!prior;
  $("back").textContent=prior?"← "+views[prior.view].title+" · "+prior.target+(views[prior.view].page?" · Página "+(prior.page+1):""):"";
  $("query-form").hidden=key==="server"||key==="inbox";
  $("inbox").hidden=key!=="inbox";
  $("case-filters").reset();
  emptyInbox();
  stopPolling();
  $("monitor-actions").hidden=key!=="server";
  $("history").hidden=true;
  view=key;clearResult();page=0;const settings=views[key];$("view-title").textContent=settings.title;$("view-description").textContent=settings.description;$("target-label").textContent=settings.label;$("target-id").value="";$("inventory-field").hidden=!settings.inventory;$("size-field").hidden=!settings.page;for(const button of document.querySelectorAll("[data-view]"))button.setAttribute("aria-pressed",String(button.dataset.view===key));status("query-status","Introduce un identificador para comenzar.");
  $("lookup").value="id";searchMode();
  if(key==="server")loadServer();
  if(key==="inbox")loadInbox(0);
}
$("refresh-server").addEventListener("click",loadServer);
const readings=[];
let pollTimer;
function stopPolling(){
  clearTimeout(pollTimer);
  $("auto-server").checked=false;
}
function schedulePoll(){
  clearTimeout(pollTimer);
  if(view==="server"&&$("auto-server").checked&&!document.hidden)
    pollTimer=setTimeout(loadServer,15000);
}
$("auto-server").addEventListener("change",schedulePoll);
document.addEventListener("visibilitychange",schedulePoll);
function eraseHistory(){
  readings.length=0;
  $("history").hidden=true;
  $("plots").replaceChildren();
  $("readings").replaceChildren();
  $("window-label").textContent="";
}
$("clear-history").addEventListener("click",eraseHistory);
function plot(metric,label,unit,color){
  const values=readings.map(r=>r[metric]);
  const valid=values.filter(v=>v!==null);
  const peak=valid.length?Math.max(...valid):0;
  const card=document.createElement("article");
  const latest=document.createElement("strong"),note=document.createElement("small");
  card.textContent=label;
  latest.textContent=values.at(-1)===null?"Sin muestra":values.at(-1)+unit;
  note.textContent=valid.length?"Máximo "+peak+unit:"Sin datos del Master";
  const canvas=document.createElement("canvas");
  canvas.width=600;canvas.height=168;
  canvas.setAttribute("aria-hidden","true");
  const ctx=canvas.getContext("2d");
  ctx.fillStyle="#33404d";
  for(const y of [10,84,158])ctx.fillRect(0,y,600,1);
  ctx.strokeStyle=ctx.fillStyle=color;
  ctx.lineWidth=4;
  const start=readings[0].time,span=readings.at(-1).time-start;
  let previous=null;
  values.forEach((value,i)=>{
    if(value===null){previous=null;return;}
    const x=span?10+580*(readings[i].time-start)/span:300;
    const y=158-148*value/Math.max(1,peak);
    if(previous&&readings[i].time-previous.time<=30000){
      ctx.beginPath();ctx.moveTo(previous.x,previous.y);ctx.lineTo(x,y);ctx.stroke();
    }
    ctx.beginPath();ctx.arc(x,y,5,0,Math.PI*2);ctx.fill();
    previous={x,y,time:readings[i].time};
  });
  card.append(latest,canvas,note);
  $("plots").append(card);
}
function recordCheck(data){
  const sample=data.sample;
  readings.push({time:Date.now(),online:sample?sample.channels.reduce((n,c)=>n+Number(c.online),0):null,
    memory:sample?Number((Number(sample.workingBytes)/1048576).toFixed(1)):null,check:Number(data.checkMs)});
  if(readings.length>60)readings.shift();
  const clock=r=>new Date(r.time).toLocaleTimeString("es-DO",{hour12:false});
  $("history").hidden=false;
  $("window-label").textContent=clock(readings[0])+" – "+clock(readings.at(-1))+" · Consultas guardadas "+readings.length+"/60";
  $("plots").replaceChildren();
  plot("online","Cuentas conectadas","","#80e2be");
  plot("memory","Memoria del Master"," MiB","#8fbfff");
  plot("check","Verificación SQL y auditoría"," ms","#ffd4a3");
  $("readings").replaceChildren();
  for(const r of readings){
    const row=document.createElement("tr");
    for(const value of [clock(r),r.online,r.memory,r.check]){
      const cell=document.createElement("td");cell.textContent=value??"—";row.append(cell);
    }
    $("readings").prepend(row);
  }
}
async function loadServer(){
  clearTimeout(pollTimer);
  $("history").hidden=true;
  clearResult();
  const generation=queryGeneration;
  controller=new AbortController();
  status("query-status","Verificando acceso y estado…");
  try{
    const {response,data}=await request("/api/status",{signal:controller.signal});
    if(generation!==queryGeneration)return;
    if(response.status===401)return hideSession("La sesión ha caducado.");
    if(!response.ok){stopPolling();eraseHistory();}
    if(!response.ok)return status("query-status",response.status===403?"Acceso denegado.":"No se pudo verificar el estado.",true);
    recordCheck(data);
    const info="Verificación SQL y auditoría completada en "+data.checkMs+" ms. ";
    const sample=data.sample;
    if(!sample)return status("query-status",info+"Master sin datos recientes.");
    const rows=sample.channels;
    const total=rows.reduce((sum,row)=>sum+Number(row.online),0);
    status("query-status",info+"Master "+(Number(sample.workingBytes)/1048576).toFixed(1)+" MiB · "+new Date(sample.utc).toLocaleString("es-DO"));
    renderRows(rows);
    $("result-count").textContent=rows.length+" canales · "+total+" cuentas conectadas";
    $("pagination").hidden=true;
    $("result").hidden=false;
    expiry=setTimeout(()=>{
      if(generation!==queryGeneration)return;
      clearResult();
      status("query-status","Muestra vencida. Actualiza el estado.");
    },Number(data.validMs));
  }catch{
    if(generation===queryGeneration){stopPolling();eraseHistory();status("query-status","Estado no disponible.",true);}
  }finally{
    if(generation===queryGeneration)schedulePoll();
  }
}
for(const button of document.querySelectorAll("[data-view]"))button.addEventListener("click",()=>selectView(button.dataset.view));
$("query-form").addEventListener("submit",event=>{event.preventDefault();if(busy)return;const target=$("target-id").value.trim();const byName=(view==="account"||view==="character")&&$("lookup").value==="name";if(byName?!target:!/^[0-9]+$/.test(target)){status("query-status","Identificador no válido.",true);return;}page=0;lastQuery={view,target,byName,type:$("inventory-type").value,size:Number($("page-size").value)};runQuery();});
$("previous").addEventListener("click",()=>{if(!busy&&lastQuery&&page>0){page--;runQuery();}});
$("next").addEventListener("click",()=>{if(!busy&&lastQuery){page++;runQuery();}});
async function runQuery(){
  if(!lastQuery||busy)return;const active=lastQuery,generation=++queryGeneration,session=sessionGeneration;controller?.abort();controller=new AbortController();const signal=controller.signal;
  const settings=views[active.view];let path=settings.path(encodeURIComponent(active.target));if(settings.page){const params=new URLSearchParams({offset:String(page*active.size),size:String(active.size)});if(settings.inventory)params.set("type",active.type);path+="?"+params;}
  clearCase();resetReview();clearInventory();
  if(active.view==="inventory"&&active.details)path+="&details=1";
  if(active.view==="investigation")path+="?type="+encodeURIComponent(active.type);
  busy=true;$("query-form").querySelector("button").disabled=true;$("previous").disabled=true;$("next").disabled=true;$("result").hidden=true;status("query-status","Consultando…");
  try{
    const {response,data}=active.byName
      ?await request("/api/lookup/"+active.view,{...mutation(active.target),signal})
      :await request(path,{signal});
    if(generation!==queryGeneration||session!==sessionGeneration)return;
    if(response.status===401){hideSession("La sesión ha caducado. Inicia sesión nuevamente.");return;}
    if(!response.ok||!data){const messages={400:"Consulta no válida.",403:"No tienes permiso para esta consulta.",404:"No se encontró el registro.",429:"Límite temporal de consultas alcanzado.",503:"Servicio no disponible o consulta no admitida."};if(active.details){
      lastQuery={...active,details:false};
      status("query-status",detailFailure(response.status)+" Pulsa Consultar para volver al modo básico.",true);
      return;
    }
    status("query-status",messages[response.status]||"No fue posible realizar la consulta.",true);return;}
    if(view==="investigation"){
      showCase(data.data);
      return;
    }
    if(view==="reviews"){
      showReviews(active.target,data.data.items,data.data.effective);
      return;
    }
    const rows=settings.page?data.data.items:[data.data];if(settings.inventory){
      inventoryRows=rows;
      $("load-fields").hidden=!!active.details;
      $("item-tools").hidden=false;
      $("item-context").textContent="Personaje "+active.target+" · "+types.find(([key])=>key===active.type)[1]+" · Solo esta página";
      filterInventory();
    }else if(view==="economy"){
      showEconomy(active,rows,data.data.hasMore,data.data.cases,data.data.supervisor);
    }else{
      if(view==="character")showSheet(rows[0]);
      renderRows(rows);
      $("result-count").textContent=rows.length+(rows.length===1?" registro":" registros");
    }
    $("result").hidden=false;$("pagination").hidden=!settings.page;$("page-label").textContent="Página "+(page+1);$("previous").disabled=page===0;$("next").disabled=!data.data.hasMore||(page+1)*active.size>10000;status("query-status","Consulta registrada.");
  }catch(error){if(error.name!=="AbortError"&&generation===queryGeneration)status("query-status","No fue posible realizar la consulta.",true);}
  finally{if(generation===queryGeneration){busy=false;$("query-form").querySelector("button").disabled=false;}}
}
let caseReport=null;
function clearCase(){
  caseReport=null;
  $("economy-panel").hidden=true;
  $("economy-summary").textContent="";
  $("case-list").replaceChildren();$("case-counts").textContent="";
  $("case-panel").hidden=true;
  for(const id of ["case-heading","coverage","signals"])$(id).replaceChildren();
}
function showCase(report){
  const reasons={RepeatedId:"Identificador de instancia repetido",RepeatedSlot:"Ranura repetida",MissingId:"Instancia sin identificador",NonPositive:"Cantidad no positiva"};
  const outcomes={Executed:"Ejecutado",Denied:"Denegado",Failed:"Fallido"};
  $("case-heading").textContent="Personaje "+report.characterId+" · Cuenta "+report.accountId+" · "+report.type;
  $("coverage").textContent=report.inspected+" filas de inventario"+(report.inventoryTruncated?" (muestra parcial)":"")+" · "+
    report.activity.length+" comandos"+(report.activityTruncated?" (hay más)":"")+" · "+new Date(report.generatedUtc).toLocaleString("es-DO");
  for(const item of report.signals){
    const li=document.createElement("li");
    li.textContent=reasons[item.reason]+" · Ranura "+item.slot+" · VNum "+item.itemVNum+" · Cantidad "+item.amount+" · "+item.id;
    $("signals").append(li);
  }
  if(!report.signals.length)$("signals").textContent="Sin señales en las filas revisadas.";
  renderRows(report.activity.map(row=>({...row,outcome:outcomes[row.outcome]||row.outcome})));
  $("result-count").textContent=report.signals.length+" señales";
  $("pagination").hidden=true;
  $("case-panel").hidden=false;
  $("result").hidden=false;
  caseReport=report;
  status("query-status","Consulta registrada. Protege el archivo si lo descargas.");
}
async function changeCase(evidence,action,version,expectedOwner){
  if(busy||view!=="economy"||!lastQuery)return;
  const generation=queryGeneration;
  const {target,size}=lastQuery;
  busy=true;
  try{
    const {response}=await request("/api/economy/"+target+"?offset="+page*size+"&size="+size,
      mutation({operationId:evidence.operationId,kind:evidence.kind,action,version,expectedOwner}));
    if(generation!==queryGeneration)return;
    if(response.status===401)return hideSession("Sesión vencida.");
    if(!response.ok){
      clearResult();
      return status("query-status",response.status===409?"El caso o la página cambió. Vuelve a consultar.":"No se pudo registrar la decisión. Vuelve a consultar.",true);
    }
    busy=false;
    await runQuery();
  }catch{
    if(generation===queryGeneration){clearResult();status("query-status","Verifica el historial antes de repetir la decisión.",true);}
  }
}
function renderCases(rows,cases,flags,supervisor){
  const labels={Takeover:"Reasignación supervisada",Claim:"Asignado",Release:"Liberado",Open:"Abierto",Resolved:"Resuelto",Dismissed:"Descartado",Reopen:"Reabierto"};
  const closed=c=>["Resolved","Dismissed"].includes(c.history.at(-1)?.action);
  const alerts=rows.filter(row=>row.signal&&!cases.some(c=>c.evidence.operationId===row.operationId&&c.evidence.kind===row.kind));
  const done=cases.filter(closed).length;
  $("case-counts").textContent=alerts.length+" alertas nuevas en esta página · "+(cases.length-done)+" casos activos · "+done+" cerrados";
  const entries=alerts.map(evidence=>({evidence,history:[],priority:["GoldMismatch","StockMismatch"].includes(evidence.signal)?"High":"Normal"}));
  for(const entry of [...entries,...cases].sort((a,b)=>Number(closed(a))-Number(closed(b))||Number(b.priority==="High")-Number(a.priority==="High"))){
    const {evidence:e,history,priority}=entry;
    const card=document.createElement("article"),title=document.createElement("strong");
    if(priority==="High")card.className="high";
    title.textContent=(priority==="High"?"Alta":"Normal")+" · "+flags[e.signal]+" · "+(labels[history.at(-1)?.action]||"Nueva");
    card.append(title);
    const details=document.createElement("details"),summary=document.createElement("summary");
    summary.textContent="Evidencia e historial · "+e.operationId;
    details.append(summary);
    const evidence=document.createElement("p");
    evidence.textContent=e.completedAtUtc+" · "+e.kind+" · Δ oro "+(e.goldDelta??"—")+" · Δ banco "+(e.bankDelta??"—")+" · VNum "+(e.itemVNum??"—")+" · Cantidad "+e.amount;
    details.append(evidence);
    for(const event of history){
      const line=document.createElement("p");
      line.textContent=new Date(event.utc).toLocaleString("es-DO")+" · Cuenta "+event.actor+" · "+labels[event.action];
      details.append(line);
    }
    card.append(details);
    const actions=!history.length?[["Open","Abrir caso"]]:closed(entry)?[["Reopen","Reabrir caso"]]:
      entry.assignee&&entry.assignee!==staffId?(supervisor?[["Takeover","Asumir como supervisor"]]:[]):[
        entry.assignee?["Release","Liberar caso"]:["Claim","Tomar caso"],["Resolved","Resolver caso"],["Dismissed","Descartar alerta"]];
    if(entry.assignee)title.append(" · Responsable "+entry.assignee);
    for(const [key,name] of actions){
      const button=document.createElement("button");button.className="secondary";button.type="button";button.textContent=name;
      button.onclick=()=>{
        if(key==="Takeover"&&!window.confirm("¿Asumir el caso asignado a la cuenta "+entry.assignee+"? Esta acción quedará registrada."))return;
        changeCase(e,key,history.length,key==="Takeover"?entry.assignee:undefined);
      };
      card.append(button);
    }
    $("case-list").append(card);
  }
}
function showEconomy(active,rows,hasMore,cases,supervisor){
  const names={Trade:"Intercambio",Listing:"Publicación",PriceChange:"Cambio de precio",Purchase:"Compra",Recollect:"Cobro"};
  const flags={StockMismatch:"Descuadre de unidades",GoldMismatch:"Descuadre de oro",InvalidTrade:"Intercambio irregular",InvalidPrice:"Precio negativo"};
  renderCases(rows,cases,flags,supervisor);
  const sum=key=>rows.reduce((total,row)=>total+BigInt(row[key]??0),0n).toString();
  const totals={gold:sum("goldDelta"),bank:sum("bankDelta")};
  const signals=rows.filter(row=>row.signal).length;
  $("economy-summary").textContent="Personaje "+active.target+" · Variación de oro "+totals.gold+" · Banco "+totals.bank+" · Señales "+signals;
  $("economy-panel").hidden=false;
  $("result-count").textContent=rows.length+" operaciones";
  renderRows(rows.map(row=>({"Fecha UTC":row.completedAtUtc,"Movimiento":names[row.kind],"Revisión":flags[row.signal]??"—",
    "Δ oro":row.goldDelta,"Δ banco":row.bankDelta,"Anuncio":row.listingId,"VNum":row.itemVNum,
    "Unidades o ítems afectados":row.amount,"Operación":row.operationId})));
  caseReport={characterId:active.target,generatedUtc:new Date().toISOString(),page:page+1,pageSize:active.size,hasMore,totals,signals,rows,cases};
}
$("export-economy").addEventListener("click",downloadReport);
$("export-case").addEventListener("click",downloadReport);
function downloadReport(){
  if(!caseReport||!["investigation","economy"].includes(view)||busy)return;
  const link=document.createElement("a");
  const url=URL.createObjectURL(new Blob([JSON.stringify(caseReport,null,2)],{type:"application/json"}));
  link.href=url;
  link.download=(view==="economy"?"economia-":"investigacion-")+caseReport.characterId+".json";
  link.click();
  setTimeout(()=>URL.revokeObjectURL(url),30000);
}
const permissions={Investigation:"Investigación",Moderation:"Moderación",Economy:"Economía",Events:"Eventos",Content:"Contenido",Operations:"Operaciones",Security:"Seguridad"};
for(const [key,name] of Object.entries(permissions))$("permission").add(new Option(name,key));
let effective=[];
function previewPermission(){
  const key=$("permission").value, before=effective.includes(key), after=$("proposal").value==="Grant";
  $("permission-preview").textContent=permissions[key]+" · "+(before?"Activo":"Inactivo")+" → "+(after?"Activo":"Inactivo")+
    (before===after?" · Sin cambio":" · Simulación de la categoría, sujeta al perfil y al rango");
}
$("proposal").addEventListener("change",previewPermission);
$("permission").addEventListener("change",previewPermission);
function resetReview(){
  effective=[];
  $("permission-summary").textContent="";
  $("permission-preview").textContent="";
  $("review-form").hidden=true;
  $("review-context").textContent="";
  $("review-form").reset();
}
$("review-form").addEventListener("submit",event=>{
  event.preventDefault();
  sendReview($("proposal").value,null);
});
async function sendReview(action,requestId){
  if(busy||view!=="reviews"||!lastQuery)return;
  const target=lastQuery.target,confirm=$("confirm-account").value;
  if(confirm!==target)return status("query-status","Escribe la cuenta consultada para confirmar.",true);
  const generation=queryGeneration;
  busy=true;
  $("confirm-account").value="";
  try{
    const {response}=await request("/api/reviews/"+target,mutation({action,requestId,permission:requestId?null:$("permission").value,confirm}));
    if(generation!==queryGeneration)return;
    if(response.status===401)return hideSession("Sesión vencida.");
    if(!response.ok){
      clearResult();
      return status("query-status",response.status===403?"Revisión no autorizada.":response.status===409?"Solicitud duplicada, vencida o ya resuelta. Vuelve a consultar.":"No se pudo confirmar. Consulta el historial.",true);
    }
    busy=false;
    await runQuery();
  }catch{
    if(generation===queryGeneration){clearResult();status("query-status","Comprueba el historial antes de repetir la operación.",true);}
  }
}
function showReviews(target,items,current){
  effective=current;
  $("permission-summary").textContent="Permisos efectivos de la consola · "+(current.map(key=>permissions[key]).join(", ")||"Ninguno");
  previewPermission();
  $("review-context").textContent="Cuenta "+target+" · Confirma el número antes de proponer o decidir.";
  $("review-form").hidden=false;
  $("pagination").hidden=true;
  $("result-count").textContent=items.length+" solicitudes";
  const header=document.createElement("tr");
  for(const label of ["Propuesta","Autor","Estado","Revisor","Creación","Decisión local","Reversión prevista","Acción"]){
    const th=document.createElement("th");th.textContent=label;header.append(th);
  }
  $("table-head").replaceChildren(header);
  $("table-body").replaceChildren();
  for(const item of items){
    const row=document.createElement("tr");
    const state={Pending:"Pendiente",Approved:"Aprobada sin aplicar",Rejected:"Rechazada",Expired:"Vencida",Changed:"Perfil cambiado o sin referencia"}[item.state];
    const bit=2**Object.keys(permissions).indexOf(item.permission);
    const prior=(Number(item.baseline)&bit)!==0;
    const undo=item.baseline==null?"Sin referencia":prior===(item.proposal==="Grant")?"Sin cambio":(prior?"Restituir ":"Retirar ")+permissions[item.permission];
    for(const value of [(item.proposal==="Grant"?"Conceder ":"Retirar ")+permissions[item.permission],item.author,state,item.reviewer??"—",new Date(item.created).toLocaleString("es-DO"),item.decided?new Date(item.decided).toLocaleString("es-DO"):"—",undo]){
      const cell=document.createElement("td");cell.textContent=value;row.append(cell);
    }
    const actions=document.createElement("td");
    if(["Pending","Changed"].includes(item.state)&&item.author!==staffId){
      for(const [key,name] of [["Approve","Aprobar"],["Reject","Rechazar"]]){
        if(item.state==="Changed"&&key==="Approve")continue;
        const button=document.createElement("button");button.type="button";button.className="secondary";button.textContent=name;
        button.onclick=()=>sendReview(key,item.id);actions.append(button);
      }
    }
    row.append(actions);$("table-body").append(row);
  }
  $("result").hidden=false;
  status("query-status","Revisión local. Ningún permiso se aplica al juego.");
}
function openRelated(query){
  selectView(query.view,true);
  if(query.byName){$("lookup").value="name";searchMode();}
  $("target-id").value=query.target;
  $("page-size").value=String(query.size);
  $("inventory-type").value=query.type;
  page=query.page;
  lastQuery=query;
  runQuery();
}
$("back").addEventListener("click",()=>{
  if(trail.length)openRelated(trail.pop());
});
function relatedActions(item){
  const cell=document.createElement("td");
  const group=document.createElement("div");
  group.className="related";
  cell.append(group);
  function add(label,destination,id){
    if(typeof id!=="string"||!/^\d{1,19}$/.test(id))return;
    const button=document.createElement("button");
    button.type="button";
    button.className="secondary";
    button.textContent=label;
    button.addEventListener("click",()=>{
      if(busy||!lastQuery)return;
      trail.push({...lastQuery,page});
      if(trail.length>10)trail.shift();
      openRelated({view:destination,target:id,page:0,size:lastQuery.size,type:"Main"});
    });
    group.append(button);
  }
  if(view==="account"){
    add("Ver personajes","characters",item.accountId);
    add("Ver comandos","audit",item.accountId);
  }else if(view==="characters"){
    add("Abrir ficha","character",item.characterId);
  }else if(view==="character"){
    add("Ver cuenta","account",item.accountId);
    add("Ver economía","economy",item.characterId);
    add("Investigar","investigation",item.characterId);
    add("Ver inventario","inventory",item.characterId);
  }
  return cell;
}
function renderRows(rows){const head=$("table-head"),body=$("table-body");head.replaceChildren();body.replaceChildren();if(!rows.length){const row=document.createElement("tr"),cell=document.createElement("td");cell.textContent="No hay registros en esta página.";row.append(cell);body.append(row);return;}const keys=Object.keys(rows[0]);const header=document.createElement("tr");for(const key of keys){const th=document.createElement("th");th.scope="col";th.textContent=labels[key]||key;header.append(th);}const linked=["account","characters","character"].includes(view);
if(linked){
  const actions=document.createElement("th");
  actions.scope="col";
  actions.textContent="Consultas relacionadas";
  header.append(actions);
}
head.append(header);for(const item of rows){const row=document.createElement("tr");for(const key of keys){const td=document.createElement("td");const value=item[key];
td.textContent=key==="type"?(types.find(([id])=>id===value)?.[1]??value):key==="authority"&&value==="User"?"Usuario":value??"—";row.append(td);}if(linked)row.append(relatedActions(item));body.append(row);}}
checkSession();setInterval(()=>{if(!$("console").hidden){const generation=sessionGeneration;request("/api/session").then(({response})=>{if(generation===sessionGeneration&&response.status===401)hideSession("La sesión ha caducado. Inicia sesión nuevamente.");}).catch(()=>{});}},30000);

window.addEventListener("pageshow",event=>{if(event.persisted){hideSession();checkSession();}});
