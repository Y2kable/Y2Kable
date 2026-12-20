"""Stage a complete offline role package from a JSON build configuration.
Usage: python Stage-Role.py build.json
Required keys: Role (Host/Client), Version, BaselinePackage, Setup,
Manual, Uninstaller, Output, Components ({name: {Directory, Version}}).
All paths are relative to the configuration file unless absolute.
Build current projects self-contained before staging. Run isolated installer
and application checks before compressing Output for distribution.
"""
from public_beta import development_file, check_public_paths
from pathlib import Path
import sys,json,hashlib,shutil,uuid,ctypes
config=Path(sys.argv[1]).resolve();c=json.loads(config.read_text(encoding='utf-8-sig'))
def path(n):return (config.parent/c[n]).resolve()
def sha(p):
 with p.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def executable_version(p):
 version=ctypes.windll.version;size=version.GetFileVersionInfoSizeW(str(p),None)
 assert size, 'Executable has no version information: '+str(p)
 data=ctypes.create_string_buffer(size)
 assert version.GetFileVersionInfoW(str(p),0,size,data)
 pointer=ctypes.c_void_p();length=ctypes.c_uint()
 assert version.VerQueryValueW(data,'\\',ctypes.byref(pointer),ctypes.byref(length))
 fixed=ctypes.cast(pointer,ctypes.POINTER(ctypes.c_uint32))
 return (fixed[2]>>16,fixed[2]&65535,fixed[3]>>16,fixed[3]&65535)
role=c['Role'];assert role in ('Host','Client')
required={role,'Settings','Station','Sender'}|({'Admin','Server','Portal'} if role=='Host' else set())
assert required<=c['Components'].keys(),'Every role must include Stream Sender, Settings and Station'
if executable_version(path('Setup')) < (1,6,0,0):
 raise ValueError('Independent component packages require Setup 1.6.0 or newer')
if executable_version(path('Uninstaller')) < (1,0,6,0):
 raise ValueError('Component-only receipts require Uninstaller 1.0.6 or newer')
old=path('BaselinePackage');pkg=json.loads((old/'release.json').read_text(encoding='utf-8-sig'));assert pkg['Role']==role
files={f['Path']:old/'Payload'/f['Sha256'] for f in pkg['Files']};previous=pkg['Files']
for name,build in c['Components'].items():
 if build.get('FromBaseline'):
  assert build['Version']==pkg['ComponentVersions'][name], 'Baseline component version changed without a build'
  continue
 folder=(config.parent/build['Directory']).resolve();assert folder.is_dir();prefix='Programs/'+name+'/'
 files={n:p for n,p in files.items() if not n.startswith(prefix) or n==prefix+'portable.txt'}
 files.update({prefix+p.relative_to(folder).as_posix():p for p in folder.rglob('*') if p.is_file() and p.suffix not in ('.pdb','.log')})
 pkg['ComponentVersions'][name]=build['Version']
assert 'Programs/Sender/Y2Kable.StreamSender.exe' in files
for name in (role,'Sender'):
 exe='Y2Kable' if name=='Host' else 'Y2Kable.Client' if name=='Client' else 'Y2Kable.StreamSender'
 runtime=json.loads(files[f'Programs/{name}/{exe}.runtimeconfig.json'].read_text())['runtimeOptions']
 assert not runtime.get('framework') and not runtime.get('frameworks'),'Self-contained builds are required'
 for dll in ('coreclr.dll','hostfxr.dll','hostpolicy.dll','PresentationFramework.dll'):assert f'Programs/{name}/{dll}' in files
if role=='Host':
 assert tuple(map(int,c['Components']['Settings']['Version'].split('.')[:4])) >= (0,5,17,0), 'Host packages require Settings-owned Tunarr recovery'
 assert executable_version(path('Setup')) >= (1,5,6,0), 'Service naming requires Setup 1.5.6 or newer for safe upgrades'
 assert executable_version(path('Uninstaller')) >= (1,0,5,0), 'Service naming requires Uninstaller 1.0.5 or newer for safe shutdown order'
 for component,exe in [('Server','Y2Kable TV Service'),('Portal','Y2Kable Control Service')]:
  assert f'Programs/{component}/{exe}.exe' in files, 'Build both renamed services'
  assert not any(n.startswith(f'Programs/{component}/Y2Kable.Server.') for n in files), 'Publish into a clean folder; do not ship retired service filenames'
 if tuple(map(int,c['Version'].split('.'))) >= (0,3,36,0):
  assert executable_version(path('Setup')) >= (1,7,2,0), 'Use Host Setup with starter channel descriptions and artwork'
  prefix='Programs/Server/Starter Channels/'
  starters=Path(__file__).resolve().parents[1]/'Development/Y2Kable.Server/Starter Channels'
  files={n:p for n,p in files.items() if not n.startswith(prefix)}
  files.update({prefix+p.relative_to(starters).as_posix():p for p in starters.rglob('*') if p.is_file()})
  expected={'Cartoon Clubhouse':'b72fb31c-77b4-4b90-9a21-95306c27c3ef','PIXEL':'d85345ad-cab8-47e5-a463-5151fc2819e1','Xtreme':'a8f2ca88-a5a4-4f96-a3e7-dac4b0dbaeac','BOOM!':'ac4c90b2-487f-46b4-a524-e8ce08594221','VERSUS!':'5eb2ba14-7711-4457-9013-e5c9546d146f'}
  for manifest in starters.glob('*/channel.json'):
   record=json.loads(manifest.read_bytes())
   name=record['Name']
   if name in expected:
    assert expected.pop(name)==record['ChannelVin'] and record['Description'].strip(), 'Check starter identity and description: '+name
    bug=manifest.parent/'Images'/record['Branding']['DefaultAsset']
    assert sha(bug)==bug.stem, 'Missing or incorrect starter artwork: '+name
  assert not expected, 'Missing starter channels: '+', '.join(expected)
 if tuple(map(int,c['Version'].split('.'))) >= (0,3,34,0):
  assert executable_version(path('Setup')) >= (1,7,0,0), 'Use Setup with the Channels tab'
  assert tuple(map(int,c['Components']['Server']['Version'].split('.'))) >= (0,3,34,0), 'Use the opt-in channel service'
  channel_files=[p for n,p in files.items() if n.startswith('Programs/Server/Starter Channels/') and n.endswith('/channel.json')]
  editions=[json.loads(p.read_bytes()) for p in channel_files]
  assert editions and all(uuid.UUID(e['ChannelVin']).int and e['ChannelVersion']>0 for e in editions), 'Bundle versioned channel packages'
  assert len({e['ChannelVin'] for e in editions})==len(editions), 'Duplicate bundled channel VIN'
  if tuple(map(int,c['Version'].split('.'))) >= (0,3,35,1):
   assert any(e['Name'] in ('BOOM','BOOM!') and uuid.UUID(e['ChannelVin'])==uuid.UUID('ac4c90b2-487f-46b4-a524-e8ce08594221') for e in editions), 'Host package is missing the BOOM starter channel'
 files['Beta.ps1']=Path(__file__).resolve().parent/'Bootstrap/Beta.ps1'
 files['StationSetup.ps1']=Path(__file__).resolve().parent/'Bootstrap/StationSetup.ps1'
 runtime=Path(__file__).resolve().parent/'Runtime'
 for logical in ('StartupHelper/Startup.Core.ps1','StartupHelper/Y2Kable-Startup.ps1','Stop-Y2Kable.ps1'):
  files[logical]=runtime/logical
files={n:p for n,p in files.items() if not n.startswith('StartupHelper/TunarrRecovery/')}
files={n:p for n,p in files.items() if not development_file(n)}
manual=path('Manual')
assert manual.name=='Y2Kable User Manual.pdf', 'Use the current release manual'
for name in ('Y2Kable Experimental Beta - User Manual.pdf','Docs/Y2Kable Experimental Beta - User Manual.pdf'):
 files.pop(name,None)
setup_version=executable_version(path('Setup'))[:3]
removal_version=executable_version(path('Uninstaller'))[:3]
assert setup_version >= (1,7,5) and removal_version >= (1,0,7), 'Use Setup and Uninstaller builds that recognize the release manual'
pkg.update(SetupVersion='.'.join(map(str,setup_version)),UninstallerVersion='.'.join(map(str,removal_version)))
pkg.pop('ManualRevision',None)
files[f'Y2Kable {role} Uninstaller.exe']=path('Uninstaller')
for logical,value in c.get('Overrides',{}).items():
 assert logical in files, 'An override must replace an existing packaged file'
 assert not (role=='Host' and logical in ('Beta.ps1','StartupHelper/Startup.Core.ps1','StartupHelper/Y2Kable-Startup.ps1','Stop-Y2Kable.ps1')), 'Use the canonical Settings recovery bootstrap scripts'
 files[logical]=(config.parent/value).resolve()
for n in list(files):
 if Path(n).name==manual.name:files[n]=manual
files[manual.name]=manual;files['Docs/'+manual.name]=manual
check_public_paths(files)
dest=path('Output');assert not dest.exists();(dest/'Payload').mkdir(parents=True)
entries=[]
for n,p in sorted(files.items()):
 h=sha(p);entries.append(dict(Path=n,Sha256=h,Bytes=p.stat().st_size));blob=dest/'Payload'/h
 if not blob.exists():shutil.copy2(p,blob)
 assert sha(blob)==h
pkg.update(SchemaVersion=3,Version=c['Version'],ReleaseId=str(uuid.uuid4()),LauncherHash=sha(path('Setup')),Files=entries)
pkg['LegacyFiles']=list({(f['Path'],f['Sha256']):f for f in pkg.get('LegacyFiles',[])+previous}.values())
(dest/'release.json').write_text(json.dumps(pkg,indent=2),encoding='utf-8')
shutil.copy2(path('Setup'),dest/f'Y2Kable {role} Setup.exe');shutil.copy2(manual,dest/manual.name)
if role=='Host' and tuple(map(int,c['Version'].split('.'))) >= (0,3,34,0):
 prefix='Programs/Server/Starter Channels/'
 for logical,asset in files.items():
  if logical.startswith(prefix):
   target=dest/'Channels'/logical[len(prefix):]
   target.parent.mkdir(parents=True,exist_ok=True)
   shutil.copy2(asset,target)
print('Staged',role,c['Version'],'with integrated Stream Sender:',dest)
