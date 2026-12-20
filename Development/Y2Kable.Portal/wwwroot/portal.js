const $ = id => document.getElementById(id);
let deviceStatus=null;
let family, dirty=false, familyBusy=false, maintenanceBusy=false, refreshing=false;
let missing=[], selected=new Set(), operationRevision=0;
const text=(id,value)=>{$(id).textContent=value;};
function status(message){text('operation-status',message);}
async function api(path,method='GET',body){
  const response=await fetch('/portal/v1/'+path,{method,headers:{'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body),cache:'no-store'});
  if(response.status===401){location.replace('/');throw new Error('Please enter your PIN again.');}
  if(!response.ok){const value=await response.json().catch(()=>({}));throw new Error(value.error||'Could not complete the request. Please try again.');}
  return response.status===204?null:response.json();
}
function el(tag,value,className){const node=document.createElement(tag);if(value!==undefined)node.textContent=value;if(className)node.className=className;return node;}
function route(){const name=['dashboard','family','maintenance'].includes(location.hash.slice(1))?location.hash.slice(1):'dashboard';document.querySelectorAll('.page').forEach(page=>page.hidden=page.id!==name);document.querySelectorAll('nav a').forEach(a=>{if(a.hash==='#'+name)a.setAttribute('aria-current','page');else a.removeAttribute('aria-current');});document.title='Y2Kable Admin Tools — '+({dashboard:'Dashboard',family:'PC Controls',maintenance:'Maintenance'}[name]);$('workspace').scrollTop=0;}
window.addEventListener('hashchange',route);route();
function clock(){text('clock',new Date().toLocaleTimeString([],{hour:'numeric',minute:'2-digit'}));}clock();setInterval(clock,1000);
async function refresh(silent=false){
  if(refreshing)return;const revision=operationRevision;refreshing=true;$('refresh').disabled=true;
  try{
    const data=await api('dashboard'),s=data.snapshot;if(revision!==operationRevision)return;
    text('household-detail',data.householdOnline?'Online':'Not responding');
    text('media-detail',data.mediaOnline?'Online':'Drive unavailable');
    text('player-detail',data.player?'Running · last response '+new Date(data.player.seenAt).toLocaleTimeString():'Closed or not responding');
    text('dashboard-notice',(data.warnings||[]).join(' '));
    text('client-detail',data.clientConnections?'Discovery '+data.clientConnections.discoveryStatus.toLowerCase()+' - '+data.clientConnections.clients.filter(c=>c.online).length+' clients online':'Disabled');
    if(!s)throw new Error(data.error||'Tunarr status is unavailable.');
    const ready=s.tunarrOnline&&data.householdOnline&&data.mediaOnline;
    text('server-name','Server PC · '+data.serverIdentity.computerName);
    $('top-status').replaceChildren(el('i',undefined,'dot '+(s.tunarrOnline?'online':'offline')),document.createTextNode(ready?'Services online':'Needs attention'));
    text('system-headline',ready?'Television services are online':'A service needs attention');
    text('system-status',ready?'Online':'Needs attention');$('system-status').className='badge'+(s.tunarrOnline?' online':'');
    text('channel-count',s.channelCount.toLocaleString());text('media-count',s.availablePrograms.toLocaleString());
    text('tunarr-detail',s.tunarrOnline?'Connected · Version '+s.tunarrVersion:'Not responding');
    text('rearm','Fix Y2Kable');
    text('last-checked','Checked '+new Date(s.checkedAt).toLocaleTimeString());
    $('channel-rows').replaceChildren();
    for(const c of s.channels){const row=el('tr');[c.number,c.name,c.scheduledPrograms,c.activeSessions].forEach(v=>row.append(el('td',v)));if(c.sourceLabel)row.children[1].append(el('small',c.sourceLabel,'source-label'));row.append(el('td',c.status,c.status==='READY'||c.status==='SCHEDULED'||c.status==='STREAMING'?'status-ready':'status-warning'));$('channel-rows').append(row);}
    if(!s.channels.length){const cell=el('td',s.tunarrOnline?'No channels configured.':'Tunarr is offline. Use Fix Y2Kable to start it.');cell.colSpan=5;const row=el('tr');row.append(cell);$('channel-rows').append(row);}
    if(!silent)status(s.tunarrOnline?'Server health refreshed successfully.':'Tunarr is offline. Fix Y2Kable is available.');
  }catch(error){$('top-status').replaceChildren(el('i',undefined,'dot offline'),document.createTextNode('Status unavailable'));text('system-headline','Live status unavailable');text('system-status','Unavailable');text('tunarr-detail','Status unavailable');$('channel-rows').replaceChildren();text('channel-count','—');text('media-count','—');text('dashboard-notice',error.message);status(error.message);}
  finally{refreshing=false;$('refresh').disabled=false;}
}
$('refresh').addEventListener('click',()=>refresh());
setInterval(()=>{if(!document.hidden)refresh(true);},20000);
function markDirty(message='Unsaved changes. Choose Save changes to apply them.'){dirty=true;text('family-notice',message);}
function familyDisabled(value){familyBusy=value;document.querySelectorAll('#family-form button,#family-form input,#family-form select').forEach(node=>node.disabled=value);$('change-pin').disabled=value||!family;renderDeviceStatus();}
function renderFamily(){
  const container=$('clients');container.replaceChildren();
  family.clients.forEach(client=>{
    const row=el('section',undefined,'client-row');row.dataset.id=client.id;
    const identity=el('div',undefined,'client-identity');
    const name=el('input');name.value=client.name;name.maxLength=100;name.required=true;name.setAttribute('aria-label','PC profile name');name.dataset.field='name';
    identity.append(name,el('small',client.computerName||'Computer name unavailable'));
    const remove=el('button','Remove profile','silver remove-profile');remove.type='button';remove.addEventListener('click',()=>{readDraft();if(client.canRemove===false)return;family.clients=family.clients.filter(c=>c.id!==client.id);renderFamily();markDirty('Profile removed from this form. Save changes to apply.');});if(client.canRemove!==false)identity.append(remove);
    const settings=el('div',undefined,'client-settings');const policyStatus=el('span',client.isServer?'Checking player…':'Saved profile · no connected client','profile-status');if(client.isServer)policyStatus.id='local-policy-status';else policyStatus.dataset.clientStatus=client.id;settings.append(policyStatus);
    const playback=el('label','Playback','bedtime-label'), mode=el('select');mode.dataset.field='directPlay';mode.setAttribute('aria-label',client.name+' playback mode');
    for(const [value,label] of [['','Use PC setting'],['true','Direct Play'],['false','FFmpeg streaming']])mode.append(new Option(label,value));
    mode.value=client.directPlay==null?'':String(client.directPlay);playback.append(mode);settings.append(playback);
    const pixelation=el('label','Pixelation','bedtime-label'), pixel=el('select');pixel.dataset.field='channelSettleMilliseconds';pixel.setAttribute('aria-label',client.name+' channel-change pixelation');
    for(const [value,label] of [['','Use PC setting'],['1000','1 second'],['500','0.5 seconds'],['0','Off']])pixel.append(new Option(label,value));
    pixel.value=client.channelSettleMilliseconds==null?'':String(client.channelSettleMilliseconds);pixelation.append(pixel);settings.append(pixelation);
    for(const [field,label] of [['kidMode','Kid Mode'],['bedtime','Bedtime']]){const item=el('label',label,'toggle');const box=el('input');box.type='checkbox';box.role='switch';box.checked=client[field];box.dataset.field=field;box.setAttribute('aria-label',client.name+' '+label);item.append(box);settings.append(item);}
    const bedtime=el('div',undefined,'bedtime-label');bedtime.append(el('span','Bedtime Limit'));
    const hours=el('div',undefined,'hours');
    for(const field of ['start','end']){if(field==='end')hours.append(el('span','to'));const input=el('input');input.type='time';input.value=client[field];input.required=true;input.dataset.field=field;input.setAttribute('aria-label',client.name+' bedtime '+field);hours.append(input);}
    bedtime.append(hours);settings.append(bedtime);row.append(identity,settings);container.append(row);
  });
  if(!family.clients.length)container.append(el('p','No PC profiles. Choose Add PC profile to create one.','padded muted'));
  text('timezone','Bedtime hours use '+family.timeZoneLabel+'. Overnight schedules are supported.');
  text('policy-heading','PC Controls · '+family.server);refreshFamilyStatus();renderDeviceStatus();
}
function readDraft(){if(!family)return;for(const row of $('clients').querySelectorAll('.client-row')){const client=family.clients.find(c=>c.id===row.dataset.id);for(const input of row.querySelectorAll('[data-field]'))client[input.dataset.field]=input.dataset.field==='channelSettleMilliseconds'?(input.value===''?null:Number(input.value)):input.dataset.field==='directPlay'?(input.value===''?null:input.value==='true'):input.type==='checkbox'?input.checked:input.value;}}
async function loadFamily(){
  if(familyBusy)return;familyDisabled(true);
  try{family=await api('family');renderFamily();dirty=false;text('family-notice','Changes are saved to the same settings used by the desktop player. Player status below confirms when they are applied.');}
  catch(error){text('family-notice',error.message);}
  finally{familyDisabled(false);if(!family){$('save-family').disabled=true;$('add-profile').disabled=true;}}
}
$('family-form').addEventListener('input',()=>markDirty());
$('family-form').addEventListener('submit',async event=>{
  event.preventDefault();if(familyBusy||!family)return;readDraft();familyDisabled(true);
  try{family=await api('family','PUT',{expectedRevision:family.revision,clients:family.clients});renderFamily();dirty=false;text('family-notice','Saved. Waiting for the player to acknowledge these settings.');refreshFamilyStatus();status('PC settings saved.');}
  catch(error){text('family-notice',error.message);}finally{familyDisabled(false);}
});
$('add-profile').addEventListener('click',()=>{readDraft();const bytes=crypto.getRandomValues(new Uint8Array(16));const id=Array.from(bytes,b=>b.toString(16).padStart(2,'0')).join('');family.clients.push({id,name:'New PC',kidMode:false,bedtime:false,start:'22:00',end:'07:00',computerName:null,isLocal:false});renderFamily();markDirty('Rename the new profile, then save. Adding a profile does not pair or connect a PC.');const input=$('clients').lastElementChild.querySelector('input');input.focus();input.select();});
function confirmAction(title,message){
  return new Promise(resolve=>{const dialog=$('confirm-dialog');text('confirm-title',title);text('confirm-message',message);dialog.returnValue='cancel';dialog.addEventListener('close',()=>resolve(dialog.returnValue==='continue'),{once:true});dialog.showModal();$('confirm-cancel').focus();});
}
$('confirm-cancel').onclick=()=>$('confirm-dialog').close('cancel');
$('confirm-continue').onclick=()=>$('confirm-dialog').close('continue');
$('reload-family').addEventListener('click',async()=>{if(dirty&&!await confirmAction('Reload saved settings?','Discard the unsaved changes in this form and reload the saved household settings?'))return;loadFamily();});
$('change-pin').addEventListener('click',()=>{text('pin-error','');$('pin-form').reset();$('pin-dialog').showModal();});
document.querySelectorAll('[data-close]').forEach(button=>button.addEventListener('click',()=>$(button.dataset.close).close()));
$('pin-form').addEventListener('submit',async event=>{
  event.preventDefault();if(familyBusy)return;const form=event.currentTarget;const values=new FormData(form);readDraft();familyDisabled(true);form.querySelectorAll('button,input').forEach(n=>n.disabled=true);
  try{const saved=await api('family/pin','PUT',{expectedRevision:family.revision,currentPin:values.get('currentPin'),newPin:values.get('newPin'),confirmation:values.get('confirmation')});family.revision=saved.revision;form.reset();$('pin-dialog').close();text('family-notice','Household PIN saved.'+(dirty?' Your profile edits still need Save changes.':''));status('Household PIN updated.');}
  catch(error){text('pin-error',error.message);}finally{familyDisabled(false);form.querySelectorAll('button,input').forEach(n=>n.disabled=false);}
});
$('pin-dialog').addEventListener('cancel',event=>{if(familyBusy)event.preventDefault();});
$('pin-dialog').addEventListener('close',()=>$('pin-form').reset());
function maintenanceDisabled(value){if(value&&!maintenanceBusy)operationRevision++;maintenanceBusy=value;document.querySelectorAll('[data-action],#open-cleanup,#cleanup-dialog button,#cleanup-dialog input,#cleanup-dialog select').forEach(n=>n.disabled=value);}
const recoveryMessages={playback:'This will close Tunarr’s active stream sessions so clients can reconnect cleanly. Media, schedules, metadata, favorites, and viewing history will not be changed.',repair:'This repairs automatic startup and starts missing services. A working Tunarr stays running; a stuck Tunarr may be restarted. Your saved library is preserved.'};
let jobPollBusy=false, lastJobId='', lastJobState='',jobRunning=false;
async function pollJob(){
  if(jobPollBusy)return;jobPollBusy=true;
  try{
    const {job}=await api('maintenance/status');
    if(!job)return;
    if(job.state==='running'||jobRunning)maintenanceDisabled(job.state==='running');jobRunning=job.state==='running';
    text('maintenance-notice',job.message);status(job.message);
    if(job.id!==lastJobId||job.state!==lastJobState){lastJobId=job.id;lastJobState=job.state;if(job.state!=='running')refresh(true);}
  }catch(error){text('maintenance-notice','Unable to check operation: '+error.message);}
  finally{jobPollBusy=false;}
}
async function runAction(action){
  if(maintenanceBusy)return;
  if(recoveryMessages[action]&&!await confirmAction(action==='repair'?'Fix Y2Kable?':'Repair Playback?',recoveryMessages[action]))return;
  maintenanceDisabled(true);status('Starting operation…');
  try{const result=await api('maintenance/'+action,'POST',{confirmed:!!recoveryMessages[action]});text('maintenance-notice',result.job.message);await pollJob();}
  catch(error){text('maintenance-notice',error.message);status(error.message);maintenanceDisabled(false);}
}
async function refreshFamilyStatus(){
  try{
    const value=await api('family/status'),node=$('local-policy-status');
    const label=!value.online?'Player closed · saved rules apply when it opens':value.applied?'Applied by the player'+(value.receipt.bedtimeBlocked?' · Bedtime active':value.receipt.kidMode?' · Kid Mode active':' · Normal viewing'):value.receipt?.error||'Player connected · waiting for updated settings';
    if(node)node.textContent=label;
    if(!dirty&&value.applied)text('family-notice','Saved settings are applied on '+(family?.server||'this PC')+'.');
    if(!dirty&&!familyBusy&&family&&family.revision!==value.revision)loadFamily();
  }catch(error){if($('local-policy-status'))text('local-policy-status','Player status unavailable');}
}
setInterval(()=>{if(!document.hidden){pollJob();refreshFamilyStatus();refreshDevices();}},3000);
pollJob();
document.querySelectorAll('[data-action]').forEach(button=>button.addEventListener('click',()=>runAction(button.dataset.action)));
function fillSelect(id,values,all){const select=$(id);select.replaceChildren(new Option(all,''));values.forEach(value=>select.append(new Option(value,value)));}
function seasonOf(row){return row.season==null?'Standalone / extra':String(row.season);}
function listed(){return missing.filter(row=>(!$('cleanup-show').value||row.show===$('cleanup-show').value)&&(!$('cleanup-season').value||seasonOf(row)===$('cleanup-season').value));}
function renderCleanup(){
  const rows=listed();$('cleanup-rows').replaceChildren();
  for(const item of rows){const row=el('tr');const cell=el('td');const check=el('input');check.type='checkbox';check.checked=selected.has(item.path);check.setAttribute('aria-label','Forget '+item.show+' '+item.title);check.addEventListener('change',()=>{if(check.checked)selected.add(item.path);else selected.delete(item.path);cleanupCount();});cell.append(check);row.append(cell);[item.show,item.season==null?'Standalone / extra':'S'+String(item.season).padStart(2,'0')+' E'+String(item.episode??0).padStart(2,'0'),item.title,item.path].forEach(value=>row.append(el('td',value)));$('cleanup-rows').append(row);}
  if(!rows.length){const row=el('tr');const cell=el('td',missing.length?'No missing content matches these filters.':'No missing content to clean up.');cell.colSpan=5;row.append(cell);$('cleanup-rows').append(row);}
  cleanupCount();
}
function cleanupCount(){text('cleanup-notice',missing.length+' missing files kept for later · '+selected.size+' selected. Forgetting removes their saved setup, not video files.');}
function seasons(){fillSelect('cleanup-season',[...new Set(missing.filter(row=>!$('cleanup-show').value||row.show===$('cleanup-show').value).map(seasonOf))],'All seasons');renderCleanup();}
async function inspect(){
  if(maintenanceBusy)return;maintenanceDisabled(true);text('cleanup-notice','Checking registered files…');
  try{missing=await api('cleanup/inspect','POST',{});selected.clear();fillSelect('cleanup-show',[...new Set(missing.map(row=>row.show))],'All programs');seasons();}
  catch(error){text('cleanup-notice',error.message);}
  finally{maintenanceDisabled(false);}
}
$('open-cleanup').addEventListener('click',()=>{$('cleanup-dialog').showModal();inspect();});
$('cleanup-dialog').addEventListener('cancel',event=>{if(maintenanceBusy)event.preventDefault();});
$('inspect-again').addEventListener('click',inspect);
$('cleanup-show').addEventListener('change',seasons);$('cleanup-season').addEventListener('change',renderCleanup);
$('select-listed').addEventListener('click',()=>{listed().forEach(row=>selected.add(row.path));renderCleanup();});
$('clear-selection').addEventListener('click',()=>{selected.clear();renderCleanup();});
$('forget-selected').addEventListener('click',async()=>{
  if(maintenanceBusy)return;if(!selected.size){text('cleanup-notice','Check the missing content you want to forget.');return;}
  const rows=missing.filter(row=>selected.has(row.path));const shows=[...new Set(rows.map(row=>row.show))];const summary=shows.map(show=>show+': '+rows.filter(row=>row.show===show).length+' file(s)').join('\n');
  if(!await confirmAction('Forget selected content?','Forget '+selected.size+' selected missing files?\n\n'+summary+'\n\nTheir saved setup will be removed. No video files will be deleted. Other missing content remains kept for later. Administrative backups are retained.'))return;
  maintenanceDisabled(true);
  try{const result=await api('cleanup/forget','POST',{confirmed:true,paths:[...selected]});status(result.message);maintenanceDisabled(false);await inspect();}
  catch(error){text('cleanup-notice',error.message);}finally{maintenanceDisabled(false);}
});
$('lock').addEventListener('click',async()=>{if(dirty&&!await confirmAction('Lock this browser?','Your unsaved PC changes will be discarded.'))return;try{await api('logout','POST',{});dirty=false;location.replace('/');}catch(error){status(error.message);}});
window.addEventListener('beforeunload',event=>{if(dirty){event.preventDefault();event.returnValue='';}});
window.addEventListener('pageshow',event=>{if(event.persisted)location.reload();});
loadFamily();refresh();


let devicesBusy=false;
function renderDeviceStatus(){
  if(!deviceStatus)return;
  $('pair-device').disabled=!deviceStatus.enabled||familyBusy;
  for(const node of document.querySelectorAll('[data-client-status]')){
    const d=(deviceStatus.clients||[]).find(d=>d.profileId===node.dataset.clientStatus);
    node.textContent=!d?'Saved profile - no paired client':!d.online?'Paired - offline':d.applied?'Connected - client confirmed settings':'Connected - waiting for settings acknowledgement';
    const row=node.closest('.client-row'),identity=row.querySelector('.client-identity');
    row.querySelector('.revoke-client')?.remove();
    if(d){const button=el('button','Disconnect device','silver revoke-client');button.type='button';button.addEventListener('click',async()=>{
      if(!await confirmAction('Disconnect '+d.name+'?',"This removes this device's access. Its saved PC Controls remain. Pair it again to reconnect."))return;
      try{await api('devices/'+d.id+'/revoke','POST',{confirmed:true});await refreshDevices();}catch(error){text('family-notice',error.message);}
    });identity.append(button);}
  }
}
async function refreshDevices(){
  if(devicesBusy)return;devicesBusy=true;
  try{deviceStatus=await api('devices');renderDeviceStatus();if($('pair-dialog').open&&pairId){const p=deviceStatus.pairing;if(p?.id!==pairId||!p?.active){pairExpires=0;text('pair-countdown','This code is no longer active. If the client is connected, setup is complete. Otherwise generate a new code.');}else{pairExpires=performance.now()+Math.max(0,Date.parse(p.expiresAt)-Date.parse(p.serverTime));}}}
  catch(error){$('pair-device').disabled=true;}finally{devicesBusy=false;}
}
let pairExpires=0,pairId=null,pairGeneration=0;
function pairPolicy(){text('pair-policy',$('pair-profile').value?'The selected profile’s existing PC Controls will apply.':'New profile: Kid Mode '+($('pair-kids').checked?'on — child-safe channels only.':'off — all permitted channels.'));}
setInterval(()=>{if(!$('pair-dialog').open||!pairExpires)return;const remaining=Math.max(0,Math.ceil((pairExpires-performance.now())/1000));text('pair-countdown',remaining?'Time remaining: '+Math.floor(remaining/60)+':'+String(remaining%60).padStart(2,'0'):'Code expired. Choose Generate new code.');},1000);
$('pair-device').addEventListener('click',async()=>{
  if(dirty){text('family-notice','Save or reload your changes before pairing a new device.');return;}
  $('pair-profile').replaceChildren(new Option('Create a new profile',''));
  for(const c of family.clients.filter(c=>!c.isServer&&!(deviceStatus?.clients||[]).some(d=>d.profileId===c.id)))$('pair-profile').append(new Option(c.name,c.id));
  $('pair-kids').checked=true;$('pair-kids').disabled=false;pairExpires=0;pairId=null;pairGeneration++;text('create-pair-code','Generate code');text('pair-countdown','');text('pair-notice','Choose Generate code when the client is ready.');text('pair-instructions','On the computer you want to watch on, open Y2Kable and select '+(deviceStatus?.serverName||'this server')+'. Keep its setup window open.');text('pair-fingerprint',deviceStatus?.certificateSha256||'');pairPolicy();$('pair-dialog').showModal();
});
$('pair-profile').addEventListener('change',()=>{$('pair-kids').disabled=!!$('pair-profile').value;pairPolicy();});
$('pair-kids').addEventListener('change',pairPolicy);
$('create-pair-code').addEventListener('click',async()=>{
  $('create-pair-code').disabled=true;
  const generation=pairGeneration;
  try{const r=await api('devices/pairing','POST',{kidMode:$('pair-kids').checked,profileId:$('pair-profile').value||null});if(generation!==pairGeneration||!$('pair-dialog').open){await api('devices/pairing/cancel','POST',{id:r.grant.id});return;}pairId=r.grant.id;pairExpires=performance.now()+Math.max(0,Date.parse(r.grant.expiresAt)-Date.parse(r.serverTime));text('pair-notice','Code: '+r.grant.code+' — enter this in the client setup window. Any previous code has been replaced.');text('pair-countdown','Time remaining: 15:00');text('create-pair-code','Generate new code');text('pair-fingerprint',r.server.certificateSha256);}
  catch(error){text('pair-notice',error.message);}finally{$('create-pair-code').disabled=false;}
});
$('pair-dialog').addEventListener('close',()=>{const id=pairId;pairExpires=0;pairId=null;pairGeneration++;if(id)api('devices/pairing/cancel','POST',{id}).catch(()=>{});refreshDevices();});
refreshDevices();
