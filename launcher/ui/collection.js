/* The shelf and the Xenoblade 3 screens. The XC2 screens keep their state mounted while another title is open. */
(() => {
  'use strict';
  const root=$('trilogy'), shelf=$('tr-shelf'), detail=$('tr-detail'), page3=$('tr-sheet');
  const names={de:'Xenoblade Chronicles Definitive Edition',xc2:'Xenoblade Chronicles 2',xc3:'Xenoblade Chronicles 3'};
  const ids=Object.keys(names), art=id=>'/covers/'+(1+ids.indexOf(id));
  const num=id=>ids.indexOf(id);
  const titles={};
  let selected='xc2', displayed='xc2', page='shelf', entered=false, initial=true, busy=false;
  let noticeTimer, pad=false, lastGp=null, guardPad=false, lastHeld=[], nextMove=0, lastX, lastY;
  let editing=null, panel='', saveList=[], pendingOpen='', previousAction='', unsent=false, refreshRunning, tab=0;
  const all=(container,query)=>Array.from(container.querySelectorAll(query));
  const cover=id=>$('tr-'+id);
  const showMessage=(msg,error=false)=>{
    clearTimeout(noticeTimer);
    const el=$('tr-toast');
    el.hidden=!msg; el.textContent=msg||''; el.classList.toggle('error',error);
    noticeTimer=setTimeout(()=>{el.hidden=true;},error?5800:2500);
  };
  function request(action='refresh',extra={}) {
    if (busy) return false;
    busy=true;previousAction=action;
    root.setAttribute('aria-busy','true');
    post({t:'collection',action,id:selected,...extra});
    return true;
  }
  // The language of the whole launcher. It follows Windows until one is chosen here.
  const langName=()=>I18N.languages.find(([k])=>k===I18N.lang)?.[1]||'';
  const showLang=()=>{$('tr-lang-name').textContent=langName();};
  function chooseLang(){
    const now=state.config?.language||window.__i18n?.choice||'auto';
    const list=[['auto','Automático'],...I18N.languages];
    Menu.open($('tr-lang'),list.map(([k,name],i)=>({text:name,on:k===now,raw:i>0})),i=>{
      window.__i18n={...window.__i18n,choice:list[i][0]};
      if(state.config)state.config.language=list[i][0];
      cmd('language.set',{id:list[i][0]});
    });
  }
  // Each world is a slice of the screen to press, and its name with one line about it, which the stage carries around
  $('tr-covers').innerHTML=ids.map(id=>
    '<button type="button" id="tr-'+id+'" class="tr-cover" data-game="'+id+'" aria-label="'+names[id]+'"></button>'+
    '<div class="t" id="t-'+id+'" aria-hidden="true"><div><img draggable="false" alt="" src="'+art(id)+'l.png"><strong hidden>'+names[id]+'</strong></div>'+
    '<div class="sub"><span></span></div></div>').join('');
  all(shelf,'img').forEach(img=>{
    const missing=()=>{img.hidden=true;img.nextElementSibling.hidden=false;};
    img.onload=()=>{img.hidden=false;img.nextElementSibling.hidden=true;};
    img.onerror=missing;if(img.complete&&!img.naturalWidth)missing();
  });
  // What can be done here, said at the foot of the page and also there to be clicked
  function hints(){
    const key=(op,k,label)=>'<button type="button" tabindex="-1" data-op="'+op+'"><kbd>'+k+'</kbd><span>'+label+'</span></button>';
    const t=titles[selected], full=panel==='settings'&&editing&&t?.controls&&!t.running;
    const g=pad?(window.padGlyphs?.(lastGp,t?.controllerPrompts)||{y:'Y',b:'B'}):null;
    $('tr-keys').innerHTML=page!=='detail'||!panel?'':
      (panel==='saves'?key('saveFolder',g?g.y:'O','Abrir pasta'):'')+(full?key('mae',g?g.y:'R','Voltar ao recomendado'):'')+key('home',g?g.b:'Esc','Voltar');
  }
  function view(name){
    page=name;
    root.hidden=name==='xc2';
    document.body.classList.toggle('tr-open',!root.hidden);
    document.body.dataset.game=name==='shelf'?'shelf':selected;
    $('fit').inert=!root.hidden;
    root.dataset.view=name;
    shelf.hidden=name!=='shelf';
    clearTimeout(view.t);if(name==='shelf')view.t=setTimeout(()=>{detail.hidden=true;},300);else detail.hidden=name!=='detail'; // its words leave before it does
    $('tr-toast').hidden=true;
    AudioEngine.syncBgm();
  }
  function highlight(id){
    displayed=id;root.dataset.choice=id;Palco.choose(num(id));
  }
  function choose(id,focus=true){
    selected=id;highlight(id);
    for(const k of ids)cover(k).tabIndex=k===id?0:-1;
    if(focus)cover(id).focus({preventScroll:true});
  }
  function toShelf(){
    if(page==='xc2'){
      if(state.setup.running||state.updater.applying||state.shaderBuild.running||state.dlss.running||state.unburger.running){
        showToast('Aguarde a operação terminar antes de trocar de jogo.',true);
        return;
      }
      clearFocus();
      if(state.onboarding.open)closeOnboarding(false);
    }
    Menu.close();panel='';editing=null;page3.hidden=true;root.classList.remove('sheet-open');
    Palco.leave();view('shelf');choose(selected);request();
    guardPad=true;hints();
  }
  window.libraryBack=toShelf;
  // One step at a time, as everywhere else: from a page to the first screen of the game, from there to the shelf
  $('tr-back-xc2').addEventListener('click',()=>{if(state.onboarding.open||state.screen==='home'||state.screen==='playing')toShelf();else goScreen(state.playing.running?'playing':'home');});
  // ---------- Music: one switch and one volume for the launcher, one piece for each title ----------
  const tune=()=>selected==='de'?state.musicOne:state.musicThree;
  const heard=()=>{const m=tune();return m&&{...m,on:state.config?state.config.musicEnabled:m.on,level:state.config?.soundLevel||m.level};};
  function setMusic(change){
    const m=tune();if(!m)return;
    if(change.on&&heard().level==='off')change.level='low';
    Object.assign(m,change);
    if(state.config){if('on' in change)state.config.musicEnabled=change.on;if(change.level)state.config.soundLevel=change.level;}
    post({t:'collection',action:'music',id:selected==='de'?'de':'xc3',...change});
    showMusic();if(panel)render();
  }
  function showMusic(){
    const m=heard(), b=$('tr-music'), silent=!m||!m.on||m.level==='off'||root.classList.contains('in-game');
    b.hidden=selected==='xc2'||!m?.tracks.length;
    $('tr-music-icon').setAttribute('href',silent?'#i-mute':'#i-sound');
    b.title=silent?'Ligar a música':'Silenciar a música';b.setAttribute('aria-label',b.title);
    AudioEngine.syncBgm();
  }
  function openTitle(id) {
    if(page!=='shelf')return;
    if(!titles[id]&&id!=='xc2'){
      if(!busy)request();
      pendingOpen=id;return;
    }
    Menu.close();
    choose(id,false);guardPad=true;Palco.enter(num(id));
    if(id==='xc2'){
      view('xc2');
      if(!entered){entered=true;post({t:'ready'});}
      else{
        goScreen(state.playing.running?'playing':'home');
        if(!state.install?.isReadyToPlay||!state.config?.onboardingCompleted)openOnboarding('install');
        cmd('refresh');
      }
      if(!state.onboarding.open&&pad)setFocus($('playBtn'));
      return;
    }
    view('detail');
    const logo=$('tr-logo'), plain=$('tr-logo-text');
    logo.hidden=false;plain.hidden=true;plain.textContent=names[id];
    logo.onerror=()=>{logo.hidden=true;plain.hidden=false;}; // no picture of it on this computer: its name instead
    logo.src=art(id)+'l.png';logo.alt=names[id];
    show('');showMusic();
    if(id==='xc3'&&guiding)show('guide');
    $('tr-actions').querySelector('button')?.focus({preventScroll:true});
    request();
  }

  // ---------- The screens of one title ----------
  const guided=id=>id==='xc3'||id==='de'&&!!setups.de; // which games the launcher installs by itself: Xenoblade 1 only when its part of the engine came along
  const fresh=()=>guided(selected)&&!titles[selected]?.installed; // the game is not here yet: the guide is what there is to see
  let step=0, guiding=false, choosing=false, setups={xc3:null,de:null}, preparing={}, newer=null, starter={presets:[],saves:0,found:[]}; // the guide: its page, whether it is still going on, and what the program said
  const pages=()=>fresh()||guiding?['','guide']:titles[selected]?.installed&&(selected==='xc3'||titles[selected].controls)?['','saves','settings']:['','settings'];
  function show(name){
    Menu.close();
    if(name==='settings'&&panel!=='settings'){editing=cloneVideo(titles[selected].video);preferredSize=null;tab=0;}
    if(name!=='settings')editing=null;
    panel=name;
    if(name==='guide'&&fresh()&&!setups[selected]?.file&&setups[selected]?.phase!=='run')setTimeout(()=>{if(panel==='guide')request('setup');},60);
    root.classList.toggle('sheet-open',!!name);Palco.page(!!name);
    page3.hidden=!name;
    page3.scrollTop=0;
    render();hints();
  }
  function render(){
    const t=titles[selected];
    if(!t||page!=='detail')return;
    const was=document.activeElement, key=was?.closest?.('#tr-detail')&&['op','opt','cat','page','step','preset','text'].map(k=>was.dataset[k]!==undefined?'[data-'+k+'="'+was.dataset[k]+'"]':'').join('');
    const top=$('tr-list')?.scrollTop||0;
    hero(t);
    if(panel==='saves')saves();
    if(panel==='settings')settings(t);
    if(panel==='guide')guideStart(t);
    if($('tr-list'))$('tr-list').scrollTop=top;
    if(key)((panel?page3:$('tr-actions')).querySelector(key)||(panel?page3:$('tr-actions')).querySelector('button:not(:disabled)'))?.focus({preventScroll:true});
    guide();
  }
  // The words of the title. The lit one burns: the stage looks for li.on
  function hero(t){
    const setup=setups[selected], ready=preparing[selected];
    const blocked=Object.values(titles).some(x=>x.running)&&!t.running, mine=$('tr-actions').querySelector('li.on')?.dataset.k||'play';
    const say=t.running?'Jogo em execução':blocked?'Feche o outro jogo para iniciar.':!t.installed?(fresh()?'A partir do seu arquivo .nup':'Localize o jogo neste computador para começar.'):
      (selected==='xc3'||t.controls)&&savesNow()[0]?'Último save · '+savesNow()[0].date:'';
    const words=[ready?['play','data-op="play"',ready.play?'Preparando':'Jogar',ready.play?'<b data-raw>'+ready.percent+'%</b> <span>O jogo abre quando terminar</span>':'<b data-raw>'+ready.percent+'%</b> <span>Preparando os efeitos do jogo</span>']:t.installed?['play','data-op="play"'+(t.running||blocked?' disabled':''),t.running?'Em execução':'Jogar',say]:fresh()?['play','data-page="guide"',setup?.phase==='run'?'Instalando':'Instalar jogo',setup?.phase==='run'?Math.floor(setup.percent)+'%':setup?.resume?'Continua de onde parou':say]:['play','data-op="locate"','Localizar jogo',say]];
    if(ready)words.push(['skip','data-op="prepareSkip"','Jogar sem esperar','O jogo pode travar um pouco na primeira vez em cada lugar']);
    if(fresh()&&setup?.phase!=='run')words.push(['locate','data-op="locate"','Já tenho instalado','Escolha a pasta do jogo']);
    if(pages().includes('saves'))words.push(['saves','data-page="saves"','Saves']);
    if(!fresh())words.push(['settings','data-page="settings"','Configurações',t.video?summary(t.video):'']);
    words.push(['back','data-op="back"','Voltar']);
    const html=words.map(([k,at,label,small],i)=>'<li data-k="'+k+'" data-come="'+(1.12+i*.08)+'" class="'+(i?'':'big')+(k===mine?' on':'')+'"><button type="button" '+at+'>'+label+'</button>'+(small?'<small>'+(ready&&k==='play'?small:esc(small))+'</small>':'')+'</li>').join('');
    if($('tr-actions').dataset.was!==html){$('tr-actions').dataset.was=html;$('tr-actions').innerHTML=html;}
  }
  const burn=li=>{if(li)all($('tr-actions'),'li').forEach(x=>x.classList.toggle('on',x===li));};
  for(const type of ['pointerover','focusin'])$('tr-actions').addEventListener(type,e=>burn(e.target.closest('li')));
  // Xenoblade 1 names each screen on the ribbon with the ring, at the top left, as its own menus do
  const ribbon=name=>selected!=='de'?'':'<div class="ribbon"><svg viewBox="0 0 440 58" aria-hidden="true"><path class="r0" d="M0 0H424q9 0 5 8L415 35q-4 7-12 7H92q-10 0-16 6-13 10-30 10Q18 58 0 40Z"/><path class="r1" d="M66 9H372l6 5h34M66 34h150"/><circle class="r2" cx="37" cy="26" r="21"/><circle class="r3" cx="37" cy="26" r="15"/></svg><h1>'+name+'</h1></div>';
  const band=name=>'<div class="band"><h2>'+name+'</h2></div>';
  let savesOne=[];
  const savesNow=()=>selected==='de'?savesOne:saveList;
  function saves(){
    const one=selected==='de', saveList=savesNow(), kind=x=>x==='00a'?'Automático':x==='01'&&!one?'Rápido':'Manual '+(one?+x+1:x), slot=x=>x[0]==='m'?kind(x.slice(1))+'<small>Futuro Conectado</small>':kind(x);
    page3.dataset.page='saves';
    page3.innerHTML=ribbon('Saves')+band('Saves')+'<div class="rows3 scroll" id="tr-list">'+
      (saveList.map(s=>'<div class="r3 save">'+(s.hasImage?'<img class="thumb" alt="" src="/preview/'+(one?'one-':'')+s.slot+'.bmp?v='+s.stamp+'">':'<span class="thumb none"></span>')+
        '<span>'+slot(s.slot)+'</span><em>'+esc(s.date)+'</em></div>').join('')||'<p class="empty">Nenhum save encontrado neste perfil.</p>')+(one?guideRow('De uma pasta','Escolha a pasta com os arquivos bfsgame. Os saves daqui ficam numa cópia.',guideButton('saveFrom','Escolher pasta')):'')+'</div>';
  }
  // ---------- First steps ----------
  const GB=n=>(n/1073741824).toLocaleString(I18N.locale,{maximumFractionDigits:0})+' GB';
  const STEPS=['Conferir o arquivo','Extrair o jogo','Extrair as expansões','Preparar para o seu processador'];
  const guideRow=(name,small,value,cls='')=>'<div class="r3'+(small?' tall':'')+cls+'"><span>'+name+(small?'<small>'+small+'</small>':'')+'</span>'+value+'</div>';
  const guideButton=(op,label,more='')=>'<span class="acts"><button type="button" class="b3" data-op="'+op+'"'+more+'>'+label+'</button></span>';
  const guideNext=(op,label)=>'<div class="go3"><button type="button" class="big3" data-op="'+op+'">'+label+'</button></div>';
  function guideStart(t){
    const setup=setups[selected];
    if(t.installed&&step===0)step=1;
    if(!t.installed)step=0;
    const running=setup?.phase==='run', [title,body,say]=(step===0?guideGame:step===1?guidePicture:step===2?guideNames:guideSaves)(t);
    page3.dataset.page='guide';
    page3.innerHTML=ribbon('Instalar jogo')+'<nav class="cats3" aria-label="Guia inicial">'+(selected==='de'?['Jogo']:['Jogo','Imagem','Nomes','Save']).map((n,i)=>i===2&&!hasNames(t)?'':'<button type="button" data-step="'+i+'"'+(i===step?' aria-current="true"':t.installed?i?'':' disabled':' disabled')+'>'+n+'</button>').join('')+'</nav>'+
      band(title)+'<div class="rows3 scroll'+(step===1&&starter.dlss!=null?' many':'')+'" id="tr-list">'+body+'</div><p class="say3">'+say+'</p>';
    page3.classList.toggle('running',running);
  }
  function guideGame(){
    const s=setups[selected]||{phase:'pick'}, one=selected==='de', ready=s.phase==='ready';
    if(s.phase==='run')return ['Instalando','<div class="count3"><strong><span id="tr-pct" data-raw>'+Math.floor(s.percent)+'</span><sup>%</sup></strong><span class="track3"><i style="width:'+s.percent+'%"></i></span></div>'+
      '<ol class="steps3">'+STEPS.map((n,i)=>one&&i===2?'':'<li data-i="'+i+'" class="'+(i<s.stage?'done':i===s.stage?'on':'')+'">'+n+'<small>'+(i===s.stage&&s.detail?esc(s.detail):'')+'</small></li>').join('')+'</ol>'+
      '<div class="go3"><button type="button" class="b3" data-op="setupCancel">Cancelar</button></div>','Pode minimizar e usar o computador. Se parar no meio, depois continua de onde estava.'];
    const short=s.free!=null&&s.free<s.need;
    return ['Instalar o jogo',(ready?guideRow(names[selected]+' · '+esc(s.version||''),'<b data-raw>'+esc(s.file)+'</b>',guideButton('setupPick','Trocar arquivo'))
        :guideRow('Arquivo do jogo',one?'Switch 2 Edition 2.0.0, em formato .nup. Também dá pra arrastar para cá.':'Switch 2 Edition 3.0.0, em formato .nup. Também dá pra arrastar para cá.',guideButton('setupPick','Escolher arquivo'),' lit'))+
      guideRow('Pasta de instalação','<b data-raw>'+esc(s.target||'—')+'</b>',guideButton('setupTarget','Trocar pasta'))+
      guideRow('Espaço em disco','','<em'+(short?' class="bad"':'')+'>'+(s.free==null?'—':GB(s.free)+' livres, precisa de '+GB(s.need))+'</em>')+
      (ready&&!one?guideRow('Expansões','','<em>'+(s.future?'Todas, com Futuro Redimido':'Sem Futuro Redimido')+'</em>'):'')+
      (s.reason?'<p class="warn3">'+esc(s.reason)+'</p>':'')+
      (ready&&!s.reason?guideNext('setupStart',s.resume?'Continuar':'Instalar'):''),
      'O launcher confere o arquivo, extrai o jogo e prepara tudo para este computador. O seu arquivo não é alterado.'];
  }
  // Only on an RTX card that does not have it yet
  const dlssRow=()=>starter.dlss==null||selected!=='xc3'?'':guideRow('DLSS','Imagem melhor na sua placa RTX. Vem direto do GitHub da NVIDIA.',starter.dlss?'<em id="tr-dlss" data-raw>'+esc(starter.dlss)+'</em>':guideButton('dlss','Baixar'));
  const chosen=(p,v)=>!!v&&v.fps===p.fps&&Object.entries(p.graphics).every(([k,x])=>v.graphics[k]===x);
  function guidePicture(t){
    return ['Como você quer jogar?',starter.presets.map(p=>'<button type="button" class="r3 tall pick3" role="radio" data-preset="'+p.id+'" aria-checked="'+chosen(p,t.video)+'"><span>'+p.title+'<small>'+p.say+'</small></span>'+(p.recommended?'<em>Recomendado</em>':'')+'</button>').join('')+dlssRow()+guideNext('guideNext','Continuar'),
      'Dá pra mudar depois em Configurações.'];
  }
  function guideSaves(){
    const n=starter.saves;
    return ['Já tem um save?',(n?guideRow('Saves prontos','','<em>'+n+'</em>'):'')+
      starter.found.map((f,i)=>guideRow(esc(f.name)+' · '+(f.count===1?'1 save':f.count+' saves'),esc(f.date),guideButton('saveFound','Importar',' data-found="'+i+'"'))).join('')+
      guideRow('De uma pasta','Escolha a pasta com os arquivos bf3game, ou arraste um deles para cá.',guideButton('saveFrom','Escolher pasta'))+guideNext('guideEnd','Concluir'),
      n?'Um save importado toma o lugar destes, que ficam guardados numa cópia.':'Se não tem, é só concluir. O jogo começa do zero.'];
  }
  const hasNames=t=>I18N.lang==='pt'&&(t.texts||[]).length>2;
  const NAMES3=[['pt-br','Português · nomes ocidentais','Os nomes do lançamento em inglês.','Teach, Alexandria, Juniper, Aionios'],['pt-br-jp','Português · nomes japoneses','Os nomes do roteiro japonês. Combina com as vozes em japonês.','Shidou, Niina, Yuzuriha, Aionion'],['off','Original do jogo','Sem tradução em português.','']];
  function guideNames(t){
    return ['Quais nomes você prefere?',NAMES3.map(([id,name,say,eg])=>'<button type="button" class="r3 tall pick3" role="radio" data-text="'+id+'" aria-checked="'+(t.text===id)+'"><span>'+name+'<small>'+say+(eg?'<br><b data-raw>'+eg+'</b>':'')+'</small></span></button>').join('')+guideNext('guideNext','Continuar'),
      'Dá pra mudar depois em Configurações.'];
  }
  function pickPreset(id){
    const p=starter.presets.find(x=>x.id===id), v=titles.xc3?.video;
    if(!p||!v||chosen(p,v))return;
    const profile=cloneVideo(v);profile.fps=p.fps;Object.assign(profile.graphics,p.graphics);
    request('video',{profile});
  }
  // Installing goes on by itself: only the numbers are touched, twice a second
  function tick(id){
    const setup=setups[id], cap=$('t-'+id), on=setup?.phase==='run';
    if(on&&!titles[id]?.installed)cap.querySelector('.sub span').textContent='Instalando · '+Math.floor(setup.percent)+'%';
    if(page!=='detail'||selected!==id)return;
    if(panel===''){const small=$('tr-actions').querySelector('[data-k=play] small');if(on&&small&&$('tr-actions').dataset.on)small.textContent=Math.floor(setup.percent)+'%';else render();$('tr-actions').dataset.on=on?'1':'';return;}
    if(panel!=='guide')return;
    const li=page3.querySelectorAll('.steps3 li');
    if(!on||!li.length){render();return;}
    $('tr-pct').textContent=Math.floor(setup.percent);page3.querySelector('.track3 i').style.width=setup.percent+'%';
    li.forEach(x=>{const i=+x.dataset.i;x.className=i<setup.stage?'done':i===setup.stage?'on':'';x.lastElementChild.textContent=i===setup.stage?setup.detail||'':'';});
  }
  const fields={
    window:['Modo de tela',[['windowed','Janela'],['borderless','Sem bordas'],['fullscreen','Tela cheia']]],
    fps:['Limite de quadros',[['game','Do jogo'],['30','30 FPS'],['60','60 FPS'],['90','90 FPS'],['120','120 FPS']]],
    sync:['VSync',[['0','Desligado'],['1','Adaptativo'],['2','Estrito']]],
    latency:['Baixa latência',[['0','Desligada'],['1','Ativada'],['2','Boost']]],
    counter:['Contador de FPS',[['0','Desligado'],['1','Ligado']]]
  };
  const tabs=[
    ['Tela',['window','output_resolution','dynamic_resolution','scene_distance','hidden_scenery','fps','sync','latency','counter']],
    ['Upscaling',['upscale','resolution','dlss_preset','upscale_sharpness','upscale_mip_bias','anisotropy']],
    ['Cor e HDR',['contact_light','sun_rays','clouds','tonemap','bloom_mode','hdr','hdr_peak_nits','hdr_paper_white']],
    ['Sistema',['text','controller_prompts','battle_voice_volume','chain_attack_music','mute_unfocused','music','volume','discord_presence','minimize']]
  ];
  const providers={
    auto:'Automático',off:'Desligado',dlss_native:'DLAA · Nativo',dlss_quality:'DLSS · Qualidade',
    dlss_balanced:'DLSS · Equilibrado',dlss_performance:'DLSS · Desempenho',
    fsr4_native:'FSR 4 · Nativo',fsr4_quality:'FSR 4 · Qualidade',fsr4_balanced:'FSR 4 · Equilibrado',fsr4_performance:'FSR 4 · Desempenho',
    fsr3_native:'FSR 3.1 · Nativo',fsr3_quality:'FSR 3.1 · Qualidade',
    fsr3_balanced:'FSR 3.1 · Equilibrado',fsr3_performance:'FSR 3.1 · Desempenho',
    xess_native:'XeSS · Nativo',xess_quality:'XeSS · Qualidade',xess_ultra_quality:'XeSS · Ultraqualidade',
    xess_balanced:'XeSS · Equilibrado',xess_performance:'XeSS · Desempenho',xess_ultraperf:'XeSS · Ultra desempenho'
  };
  const details={
    scene_distance:['Distância de renderização','Ajusta o detalhe do cenário. A Máxima também amplia o capim em parte de Aetia.'],
    window:['Modo de tela','Sem bordas ocupa todo o monitor. Em janela, você pode redimensionar a área do jogo.'],
    output_resolution:['Resolução de saída','Define o tamanho da janela ou a resolução solicitada em tela cheia. Sem bordas usa o monitor.'],
    fps:['Limite de quadros','Limita os quadros por segundo.'],
    sync:['VSync','Adaptativo prioriza baixa latência. Estrito sincroniza a apresentação com o monitor.'],
    latency:['Baixa latência','Reduz o atraso dos comandos. Usa NVIDIA Reflex quando a placa tem.'],
    counter:['Contador de FPS','Exibe a taxa de quadros dentro do jogo.'],
    upscale:['Upscaling','DLAA suaviza a imagem no tamanho escolhido. DLSS, FSR e XeSS desenham menor e aumentam depois, para ganhar FPS.'],
    resolution:['Resolução interna','Escolha o tamanho da cena 3D antes da saída para o monitor.'],
    dlss_preset:['Modelo DLSS 4.5','K é o mais estável. M é mais nítido em movimento. J deixa menos rastros. L é para o modo Desempenho.'],
    upscale_sharpness:['Nitidez do FSR','Reduza se aparecer granulado no chão ou no capim.'],
    upscale_mip_bias:['Detalhe de texturas','Valores negativos mostram mais detalhe ao longe. Automático acompanha a resolução interna.'],
    anisotropy:['Filtro anisotrópico','Reduz o desfoque em superfícies inclinadas, como trilhas, estradas e pisos.'],
    contact_light:['Sombras de contato','Naturais dá sombra ao capim e profundidade a pedras e cantos do cenário. Personagens não mudam.'],
    sun_rays:['Raios de sol','Naturais deixa a luz do sol aparecer no ar, recortada por montanhas e árvores distantes. Usa a cor da névoa do jogo.'],
    dynamic_resolution:['Resolução dinâmica','Automática baixa a resolução interna só quando a placa não dá conta do limite de FPS, e volta sozinha. O DLSS entrega sempre o mesmo tamanho. Vale com DLAA e resolução de 3x para cima.'],
    hidden_scenery:['Objetos escondidos','O que está inteiro atrás de paredes e morros não é desenhado. Plantas distantes: sem diferença visível, vale de 3x para cima. Tudo: mais FPS em lugar carregado, mas de vez em quando algo ao longe pode surgir um quadro atrasado.'],
    clouds:['Nuvens','Detalhadas dá contorno e volume às mesmas nuvens do céu. Forma, lugar e cor não mudam.'],
    tonemap:['Mapeamento de tons','Ajusta o contraste e a transição entre regiões escuras e altas luzes.'],
    bloom_mode:['Bloom','O modo físico controla a intensidade do brilho em torno das fontes de luz.'],
    hdr:['Saída HDR10','Só com um monitor HDR e o HDR ligado no sistema.'],
    hdr_peak_nits:['Pico de brilho','Ajuste ao brilho máximo do monitor para preservar os detalhes das áreas claras.'],
    hdr_paper_white:['Branco de referência','Controla o brilho de referência da interface e do conteúdo SDR em HDR.'],
    discord_presence:['Atividade no Discord','Mostra no seu perfil a capa, a campanha e o tempo de jogo.'],
    text:['Tradução em português','Português com os nomes ocidentais, como Teach e Juniper, ou os japoneses, como Shidou e Yuzuriha.'],
    controller_prompts:['Ícones do controle','Estilo dos botões na tela do jogo. Automático segue o controle conectado. Pode ser alterado com o jogo aberto.'],
    battle_voice_volume:['Vozes de batalha','Volume das falas durante o combate. Cutscenes, exploração e menus não mudam. Pode ser alterado com o jogo aberto.'],
    chain_attack_music:['Música do Ataque em Cadeia','Desligado mantém a música da batalha durante o Ataque em Cadeia. Pode ser alterado com o jogo aberto.'],
    mute_unfocused:['Silenciar em segundo plano','Silencia o áudio do jogo quando a janela perde o foco. Pode ser alterado com o jogo aberto.'],
    music:['Música','A trilha é lida da sua cópia do jogo.'],
    volume:['Volume','Vale para a música e os sons da interface.'],
    minimize:['Minimizar ao jogar','Recolhe o launcher quando o jogo abre.']
  };
  const labels={
    scene_distance:{original:'Original',long:'Ampliada',max:'Máxima'},
    upscale:providers,dlss_preset:{auto:'Automático',j:'J · Menos rastros',k:'K · Transformer',m:'M · Transformer v2',l:'L · Desempenho'},
    contact_light:{original:'Original',natural:'Naturais'},
    sun_rays:{original:'Original',natural:'Naturais'},
    clouds:{original:'Original',detailed:'Detalhadas'},
    dynamic_resolution:{auto:'Automática',original:'Desligada'},
    hidden_scenery:{plants:'Pular plantas distantes',skip:'Pular tudo',original:'Desenhar'},
    tonemap:{native:'Original',gt7:'GT7',agx:'AgX',uchimura:'Uchimura',pbr_neutral:'PBR neutro'},
    bloom_mode:{native:'Original',physical:'Físico'},
    output_resolution:{auto:'Automática',desktop:'Área de trabalho'},
    text:{'pt-br':'Nomes ocidentais','pt-br-jp':'Nomes japoneses',off:'Desligada'},
    controller_prompts:{auto:'Automático',switch:'Nintendo Switch',playstation:'PlayStation',xbox:'Xbox'},
    volume:{off:'Mudo',low:'Baixo',med:'Médio',high:'Alto'},
    anisotropy:{'0':'Original'},upscale_mip_bias:{auto:'Automático'}
  };
  const OWN=['minimize','music','volume','text','controller_prompts','battle_voice_volume','mute_unfocused','chain_attack_music']; // kept by the launcher or live-reloaded by the game: they can change at any time
  const cloneVideo=v=>v?{...v,graphics:{...v.graphics}}:null;
  function valueOf(key,v=editing){
    if(key==='minimize')return titles[selected].minimize?'1':'0';
    if(key==='text')return titles[selected].text??null;
    if(key==='controller_prompts')return titles[selected].controllerPrompts??null;
    if(key==='battle_voice_volume')return titles[selected].battleVoice??null;
    if(key==='mute_unfocused')return titles[selected].muteUnfocused??null;
    if(key==='chain_attack_music')return titles[selected].chainAttackMusic??null;
    if(OWN.includes(key)){const m=heard();return selected==='xc2'||!m?.tracks.length?null:key==='volume'?m.level:!m.on||m.level==='off'?'':(m.tracks.find(t=>t.id===m.track)||m.tracks[0]).id;}
    return fields[key]?v?.[key]:v?.graphics?.[key];
  }
  // The runtime still accepts a scale. Keep this implementation detail
  // out of the UI, and keep the requested height across provider changes.
  let preferredSize=null;
  const sizesFor=mode=>titles[selected].controls?.resolutions?.[mode]||[];
  const renderSize=(scale,mode=valueOf('upscale'))=>sizesFor(mode).find(r=>r.scale===scale);
  const dimensions=r=>r.width+' × '+r.height;
  function sizeLabel(r){
    return ({'1280x720':'HD','1920x1080':'Full HD','2560x1440':'Quad HD',
      '3840x2160':'4K UHD'})[r.width+'x'+r.height]||r.height+'p';
  }
  function optionText(key,v){
    if(key==='minimize')return v==='1'?'Sim':'Não';
    if(key==='music')return tune().tracks.find(t=>t.id===v)?.title||'Desligada';
    if(key==='battle_voice_volume')return v==='0'?'Mudo':v+'%';
    if(fields[key])return fields[key][1].find(x=>x[0]===v)?.[1]??v;
    if(key==='text'&&selected==='de'&&v==='pt-br')return 'Português';
    if(labels[key]?.[v])return labels[key][v];
    const n=Number(v).toLocaleString(I18N.locale,{maximumFractionDigits:3});
    switch(key){
      case 'output_resolution':return v.replace('x',' × ');
      case 'upscale_sharpness':return Math.round(Number(v)*100)+'%';
      case 'upscale_mip_bias':return n;
      case 'anisotropy':return v+'×';
      case 'hdr_peak_nits':case 'hdr_paper_white':return v+' nits';
      default:return v==='1'?'Ligado':v==='0'?'Desligado':v;
    }
  }
  function choices(key){
    if(key==='minimize')return ['0','1'];
    if(key==='music')return ['',...tune().tracks.map(t=>t.id)];
    if(key==='text')return titles[selected].texts||[];
    if(key==='controller_prompts')return ['auto','switch','playstation','xbox'];
    if(key==='battle_voice_volume'){const base=['0','10','20','30','40','50','60','70','80','90','100'], now=valueOf(key); return now!=null&&!base.includes(now)?[...base,now].sort((a,b)=>+a-+b):base;}
    if(key==='mute_unfocused'||key==='chain_attack_music')return ['0','1'];
    if(key==='volume')return ['off','low','med','high'];
    if(key==='resolution'){
      const now=valueOf(key), kept=titles[selected].video?.graphics, mode=valueOf('upscale');
      return sizesFor(mode).filter(r=>r.standard||r.scale===now||(mode===kept?.upscale&&r.scale===kept.resolution)).map(r=>r.scale);
    }
    return fields[key]?fields[key][1].map(x=>x[0]):titles[selected].controls?.choices?.[key]||[];
  }
  function inactive(k){
    const up=valueOf('upscale')||'';
    if(k==='dlss_preset'&&!up.startsWith('dlss_')&&up!=='auto')return 'Disponível com DLSS ou DLAA.';
    if(k==='upscale_sharpness'&&!up.startsWith('fsr')&&up!=='auto')return 'Disponível com FSR.';
    if(k.startsWith('hdr_')&&valueOf('hdr')!=='1')return 'Ative a saída HDR10 para ajustar este valor.';
    if(k==='output_resolution'&&valueOf('window')==='borderless')return 'Sem bordas usa a resolução do monitor. Escolha Janela ou Tela cheia para ajustar.';
    return '';
  }
  function summary(v){
    const fps=v.fps==='game'?'Ritmo do jogo':v.fps==='0'?'Sem limite':v.fps+' FPS';
    const up=v.graphics?.upscale, r=sizesFor(up).find(x=>x.scale===v.graphics?.resolution);
    return [r?r.height+'p '+(up==='off'||up==='auto'?'':(providers[up]||'').replace(/ · .*/,'')):providers[up]||'',up==='off'?'Upscaling desligado':up==='auto'?'Upscaling automático':'',fps].map(x=>x.trim()).filter(Boolean).join(' · ');
  }
  // Kept as soon as it changes, like the settings of Xenoblade 2. A change made while one is being written goes next.
  function keep(){
    unsent=!request('video',{profile:editing});
  }
  function selectValue(key,value){
    if(key==='minimize'){request('minimize',{value:value==='1'});return;}
    if(key==='music'){setMusic(value?{on:true,track:value}:{on:false});return;}
    if(key==='volume'){setMusic({level:value});return;}
    if(key==='text'){request('text',{id:selected,value});return;}
    if(key==='controller_prompts'){request('controllerPrompts',{id:selected,value});return;}
    if(key==='battle_voice_volume'){request('battleVoice',{value});return;}
    if(key==='mute_unfocused'){request('muteUnfocused',{id:selected,value});return;}
    if(key==='chain_attack_music'){request('chainAttackMusic',{value});return;}
    if(!editing||!choices(key).includes(value)||value===valueOf(key)||titles[selected].running||inactive(key))return;
    let notice='';
    if(key==='upscale'){
      preferredSize??=renderSize(valueOf('resolution'));
      const sizes=sizesFor(value);
      if(!sizes.length)return;
      const want=preferredSize?.height||1080;
      // A legacy profile may have a non-standard size. Preserve the exact
      // selection on a round trip, even if another mode has a lower ceiling.
      const exact=sizes.find(r=>r.height===want);
      const next=exact||sizes.filter(r=>r.standard).reduce((a,b)=>
        Math.abs(a.height-want)<=Math.abs(b.height-want)?a:b);
      editing.graphics.resolution=next.scale;
      if(!exact)notice='Tamanho disponível mais próximo neste modo · '+dimensions(next);
    }
    if(key==='resolution')preferredSize=renderSize(value);
    if(fields[key])editing[key]=value;
    else editing.graphics[key]=value;
    keep();render();
    if(notice)showMessage(notice);
  }
  const isSwitch=k=>{const c=choices(k);return k==='minimize'||c.length===2&&c[0]==='0'&&c[1]==='1';};
  const isOff=(k,t)=>k==='text'?t.running:!OWN.includes(k)&&(t.running||!!inactive(k)||!choices(k).length);
  // The value, and under it one slanted mark for each choice there is, the lit one saying where this is among them
  function optionRow(k,t){
    const v=valueOf(k);
    if(v==null||(!fields[k]&&!OWN.includes(k)&&!choices(k).length))return ''; // not something this game has
    const list=choices(k), at=list.indexOf(v), r=k==='resolution'&&renderSize(v), shown=isSwitch(k)?(v==='1'?'Ligado':'Desligado'):r?dimensions(r):optionText(k,v);
    const marks=list.length>9?'<i class="long" style="--at:'+(at/Math.max(1,list.length-1)).toFixed(3)+'"></i>':list.map((_,i)=>'<i'+(i===at?' class="c"':'')+'></i>').join('');
    return '<button type="button" class="r3" data-opt="'+k+'"'+(isOff(k,t)?' disabled':'')+(isSwitch(k)?' role="switch" aria-checked="'+(v==='1')+'"':' aria-haspopup="listbox"')+'><span>'+details[k][0]+'</span>'+
      '<span class="v3"><em class="select">'+esc(shown)+'</em><span class="marks">'+marks+'</span></span></button>';
  }
  // The game in the Steam library and on the desktop: both open it at once
  let steam=[];
  function outsideRows(){
    return (steam.map(a=>{const has=a.games.includes(selected);return '<div class="r3 tall"><span>'+(steam.length>1?'Steam · <b data-raw>'+esc(a.name)+'</b>':'Steam')+'<small>'+(a.open?'Feche a Steam para mudar o atalho.':'Põe o jogo na sua biblioteca, com capa e ícone.')+'</small></span><span class="acts">'+
      (has?'<button type="button" class="b3" data-op="steamRemove" data-user="'+esc(a.user)+'"'+(a.open?' disabled':'')+'>Remover</button>':'')+'<button type="button" class="b3" data-op="steamAdd" data-user="'+esc(a.user)+'"'+(a.open?' disabled':'')+'>'+(has?'Atualizar':'Adicionar à biblioteca')+'</button></span></div>';}).join(''))+
      '<div class="r3 tall"><span>Atalho na área de trabalho<small>Abre o jogo direto.</small></span><span class="acts"><button type="button" class="b3" data-op="shortcut">Criar atalho</button></span></div>';
  }
  // The art of the first screen in the sizes of the Steam library. at: where the picture is looked at, from 0 to 1
  const STEAM={de:{x:.49,wide:.575,hero:.66,tall:.485,near:1.04},xc3:{x:.5,wide:.46,hero:.4,tall:.49,near:1}};
  async function steamPictures(id){
    const load=src=>new Promise((ok,no)=>{const i=new Image();i.onload=()=>ok(i);i.onerror=no;i.src=src;}), k=STEAM[id];
    const [back,logo]=await Promise.all([load(art(id)+'.jpg'),load(art(id)+'l.png')]);
    const make=(w,h,x,y,logoWidth,logoAt)=>{
      const c=document.createElement('canvas'), g=c.getContext('2d'), s=Math.max(w/back.width,h/back.height)*k.near, cw=w/s, ch=h/s;
      c.width=w;c.height=h;g.imageSmoothingQuality='high';
      g.drawImage(back,Math.min(back.width-cw,Math.max(0,x*back.width-cw/2)),Math.min(back.height-ch,Math.max(0,y*back.height-ch/2)),cw,ch,0,0,w,h);
      if(logoWidth){const lw=w*logoWidth,lh=lw*logo.height/logo.width;g.shadowColor='#0009';g.shadowBlur=w*.03;g.drawImage(logo,(w-lw)/2,h*logoAt-lh/2,lw,lh);}
      return c.toDataURL('image/png');
    };
    const plain=()=>{const c=document.createElement('canvas');c.width=logo.width;c.height=logo.height;c.getContext('2d').drawImage(logo,0,0);return c.toDataURL('image/png');};
    return {p:make(600,900,k.tall,.5,.86,.2),wide:make(920,430,k.x,k.wide,.5,.3),hero:make(1920,620,k.x,k.hero,0,0),logo:plain(),icon:make(256,256,k.tall,.6,.9,.3)};
  }
  function settings(t){
    const full=!!(editing&&t.controls), name=full?tabs[tab][0]:'Sistema';
    page3.dataset.page='settings';
    const cats=(full?tabs.map(([n],i)=>[n,i]):[['Sistema',0]]).map(([n,i])=>'<button type="button" data-cat="'+i+'"'+(!full||i===tab?' aria-current="true"':'')+'>'+n+'</button>').join('');
    const system=!full||tab===tabs.length-1;
    const rows=(full?tabs[tab][1]:OWN).map(k=>optionRow(k,t)).join('')+
      (system?'<div class="r3 tall"><span>Pasta do jogo<small data-raw>'+esc(t.folder||'—')+'</small></span><span class="acts">'+
        (t.installed?'<button type="button" class="b3" data-op="folder">Abrir pasta</button>':'')+
        (t.running?'':'<button type="button" class="b3" data-op="locate">'+(t.installed?'Trocar pasta':'Localizar jogo')+'</button>')+'</span></div>'+
        '<div class="r3 tall"><span>Diagnóstico<small>Salva logs, configurações e dados do PC em um arquivo .zip, sem saves.</small></span><span class="acts"><button type="button" class="b3" data-op="diagZip">Exportar .zip</button></span></div>'+
        (t.installed?outsideRows():''):'');
    page3.innerHTML=ribbon('Configurações')+'<nav class="cats3" aria-label="Categorias">'+cats+'</nav>'+band(name)+
      '<div class="rows3 scroll" id="tr-list">'+(t.installed&&!editing&&(selected==='xc3'||t.controls)?'<p class="empty">Não foi possível ler o INI. Confira a instalação.</p>':'')+rows+(full&&tab===1?dlssRow():'')+'</div><p class="say3" id="tr-guide"></p>';
  }
  function guide(el){
    const out=$('tr-guide'), row=(el||document.activeElement)?.closest?.('[data-opt]');
    if(!out)return;
    const k=row?.dataset.opt;
    let msg=titles[selected].running&&!OWN.includes(k)?'Feche o jogo para alterar os gráficos.':k?inactive(k)||(k==='text'&&selected==='de'?'Menus, legendas e missões em português. As vozes ficam como estão.':details[k][1]):'Tudo é salvo na hora.';
    if(k==='scene_distance'&&selected==='de')msg=({
      original:'Mantém as distâncias originais do cenário. Use como referência para comparar a qualidade e o FPS.',
      long:'Cenário e capim até 2× mais longe, na campanha e em Futuro Conectado.',
      max:'Objetos até 3× mais longe, com o mesmo capim da Ampliada. Pode reduzir o FPS.'})[valueOf(k)]||msg;
    else if(k==='scene_distance')msg=({
      original:'Mantém as distâncias originais do cenário. Use como referência para comparar a qualidade e o FPS.',
      long:'Amplia em até 50% a distância de detalhe de árvores, arbustos e objetos do cenário. O alcance dos inimigos é o original.',
      max:'Até 3× o alcance dos detalhes. Em Rae-Bel, o capim aparece até 2× mais longe. Experimental. Pode reduzir o FPS.'})[valueOf(k)]||msg;
    if(k==='resolution')msg='Tamanho em que a cena é desenhada. Pode variar um pouco conforme o lugar.';
    out.textContent=msg;
  }
  page3.addEventListener('focusin',e=>guide(e.target));
  page3.addEventListener('pointerover',e=>guide(e.target));
  function change(key){
    const row=page3.querySelector('[data-opt="'+key+'"]'), list=choices(key), now=valueOf(key);
    if(isSwitch(key)){selectValue(key,now==='1'?'0':'1');return;}
    Menu.open(row,list.map(v=>{
      const r=key==='resolution'&&renderSize(v);
      return {raw:key==='music'&&!!v,text:r?dimensions(r):optionText(key,v),sub:key==='music'?tune().tracks.find(t=>t.id===v)?.where||'':r&&sizeLabel(r)!==r.height+'p'?sizeLabel(r):'',on:v===now};
    }),i=>selectValue(key,list[i]));
  }
  function showCat(n){
    if(panel!=='settings'||!editing||!titles[selected].controls)return;
    tab=(n+tabs.length)%tabs.length;render();
    $('tr-list').scrollTop=0;
  }
  function back(){
    if(panel==='guide'&&step>1){step=step===3&&hasNames(titles.xc3)?2:1;render();return;}
    if(panel){const from=panel;if(from==='guide')guiding=false;show('');$('tr-actions').querySelector('[data-page="'+from+'"]')?.focus({preventScroll:true});}
    else if(page==='detail')toShelf();
  }
  function syncUpdateModal(){
    const m=newer, modal=$('tr-update-modal');
    if(!m||!modal)return;
    $('tr-upd-title').textContent=I18N.t('Novidades da atualização');
    $('tr-upd-ver').textContent=(m.current?'v'+m.current+' → ':'')+m.tag;
    $('tr-upd-notes').innerHTML=window.formatReleaseNotes?window.formatReleaseNotes(m.notes||''):esc(m.notes||'');
    const prog=$('tr-upd-prog');
    prog.hidden=!m.applying;
    if(m.applying){
      $('tr-upd-stage').textContent=m.stage?I18N.t(m.stage):I18N.t('Atualizando…');
      $('tr-upd-pct').textContent=(m.percent||0)+'%';
      $('tr-upd-fill').style.width=(m.percent||0)+'%';
      $('tr-upd-detail').textContent=m.detail||'';
    }
    const applyBtn=$('tr-upd-apply'), cancelBtn=$('tr-upd-cancel');
    applyBtn.disabled=!!m.applying;
    applyBtn.hidden=!!m.applying;
    cancelBtn.hidden=!m.applying;
  }
  function openUpdateModal(){
    if(!newer)return;
    syncUpdateModal();
    $('tr-update-modal').hidden=false;
    ($('tr-upd-apply').hidden?$('tr-upd-close'):$('tr-upd-apply')).focus({preventScroll:true});
  }
  function closeUpdateModal(){
    const modal=$('tr-update-modal');
    if(!modal||modal.hidden)return;
    modal.hidden=true;
    $('tr-update')?.focus({preventScroll:true});
  }
  function act(op,b){
    switch(op){
      case 'lang':chooseLang();break;
      case 'back':toShelf();break;
      case 'music':setMusic({on:$('tr-music-icon').getAttribute('href')==='#i-mute'});break;
      case 'home':back();break;
      case 'play':case 'locate':request(op);break;
      case 'update':openUpdateModal();break;
      case 'updateApply':b.disabled=true;cmd('update.apply');clearTimeout(act.u);act.u=setTimeout(()=>{if(!newer?.applying)b.disabled=false;},4000);break;
      case 'updateCancel':cmd('update.cancel');break;
      case 'updateClose':closeUpdateModal();break;
      case 'steamAdd':steamPictures(selected).catch(()=>({})).then(pictures=>request('steamAdd',{user:b.dataset.user,pictures}));break;
      case 'steamRemove':request(op,{user:b.dataset.user});break;
      case 'shortcut':request(op);break;
      case 'diagZip':request(op);break;
      case 'prepareSkip':post({t:'collection',action:op,id:selected});break;
      case 'folder':request('open',{what:'folder'});break;
      case 'setupPick':case 'setupTarget':request(op);break;
      case 'setupStart':request(op);break;
      case 'setupCancel':if(armed(b))post({t:'collection',action:op,id:selected});break;
      case 'guideNext':step=step===1&&hasNames(titles.xc3)?2:3;render();break;
      case 'guideEnd':guiding=false;show('');$('tr-actions').querySelector('button')?.focus({preventScroll:true});break;
      case 'dlss':choosing=panel==='guide';request('dlss',{id:'xc3'});break;
      case 'saveFrom':request('importSave',{id:selected});break;
      case 'saveFound':request('importSave',{id:'xc3',path:starter.found[+b.dataset.found]?.folder});break;
      case 'saveFolder':request('open',{what:'saves'});break;
      case 'mae':{
        const t=titles[selected];
        if(!armed(b.querySelector('span')||b)||!editing||!t.controls||t.running)break;
        Object.assign(editing.graphics,t.controls.mae);
        preferredSize=null;keep();render();
      }
    }
  }
  function receive(m){
    if(m.t==='lang'){queueMicrotask(showLang);return;}
    if(m.t==='art'){
      all(shelf,'img').forEach(img=>{if(img.hidden)img.src=img.getAttribute('src').split('?')[0]+'?v='+Date.now();});
      if(page==='detail'){const logo=$('tr-logo');logo.hidden=false;$('tr-logo-text').hidden=true;logo.src=art(selected)+'l.png?v='+Date.now();}
      Palco.arrive().then(ok=>{if(!ok&&page==='shelf'&&!sessionStorage.art){sessionStorage.art='1';location.reload();}}); // drawn still: the page itself has to ask for them again
      return;
    }
    if(m.t==='dlss3'){starter.dlss=m.at;const x=$('tr-dlss');if(x)x.textContent=m.at;return;}
    if(m.t==='open'){pendingOpen='';if(page==='shelf'){Palco.skip();}if(!(page==='detail'&&selected===m.id)&&!(page==='xc2'&&m.id==='xc2')){choose(m.id,false);openTitle(m.id);}return;}
    if(m.t==='update'){
      newer=m;const b=$('tr-update');b.hidden=false;b.disabled=false;
      $('tr-update-say').textContent=m.applying?I18N.t('Atualizando…'):I18N.t('Nova versão')+' '+m.tag;
      const does=$('tr-update-do');if(m.applying){does.dataset.raw='';does.textContent=m.percent+'%';}else{delete does.dataset.raw;does.textContent=I18N.t('Ver novidades');}
      if(!$('tr-update-modal').hidden)syncUpdateModal();
      return;
    }
    if(m.t==='toast'&&m.error&&!root.hidden&&newer&&!newer.applying){showMessage(m.text,true);$('tr-update').disabled=false;$('tr-upd-apply').disabled=false;return;}
    if(m.t==='prepare'){
      const was=preparing[m.id];preparing[m.id]=m.run?m:null;
      if(m.id==='xc2')window.renderPreparing?.(preparing.xc2);
      if(page==='detail'&&selected===m.id&&panel===''){const at=$('tr-actions').querySelector('[data-k=play] small b');if(was&&m.run&&was.play===m.play&&at)at.textContent=m.percent+'%';else render();}
      return;
    }
    if(m.t==='setup3'){setups[m.id||'xc3']=m.setup;tick(m.id||'xc3');return;}
    if(m.t!=='collection')return;
    const missing=titles.xc3&&!titles.xc3.installed;
    if('setup' in m)setups.xc3=m.setup;
    if('setupOne' in m)setups.de=m.setupOne;if(m.guide)starter=m.guide;
    busy=false;root.removeAttribute('aria-busy');
    if(m.steam)steam=m.steam;
    if(m.saves)saveList=m.saves;
    if(m.savesOne)savesOne=m.savesOne;
    if(m.music){state.musicThree=m.music;if(state.config){state.config.musicEnabled=m.music.on;state.config.soundLevel=m.music.level;}}
    if(m.musicOne)state.musicOne=m.musicOne;
    if(m.notice&&(m.error||previousAction!=='video'))showMessage(m.notice,m.error);
    for(const t of m.titles||[]){
      titles[t.id]=t;
      const button=cover(t.id), status=t.running?'Em execução':t.installed?'':setups[t.id]?.phase==='run'?'Instalando · '+Math.floor(setups[t.id].percent)+'%':'Não instalado', cap=$('t-'+t.id);
      Palco.absent(num(t.id),!t.installed);cap.classList.toggle('absent',!!status);
      cap.querySelector('.sub span').textContent=status||(t.id==='xc2'?t.place||'':(t.id==='de'?savesOne:saveList)[0]?'Último save · '+(t.id==='de'?savesOne:saveList)[0].date:'');
      button.setAttribute('aria-label',names[t.id]+(status?', '+status:''));
    }
    const running=Object.values(titles).some(t=>t.running);
    root.classList.toggle('in-game',running);Palco.sleep(running);document.body.classList.toggle('in-game',running);showMusic();
    clearTimeout(refreshRunning);
    if(running)refreshRunning=setTimeout(()=>{if(page!=='xc2'&&!busy)request();},5000);
    if((initial||pendingOpen)&&m.titles){
      initial=false;
      choose(pendingOpen||(titles.xc2?.installed?'xc2':ids.find(k=>titles[k]?.installed)||'xc2'));
      if(pendingOpen){const id=pendingOpen;pendingOpen='';queueMicrotask(()=>openTitle(id));}
    }
    if(selected==='de'&&panel==='guide'&&titles.de?.installed)show(''); // it has just arrived, and there is nothing more to ask
    const kept=titles[selected]?.video;
    if(unsent&&!m.error&&editing&&kept){editing.revision=kept.revision;previousAction='';keep();return;}
    unsent=false;
    if(missing&&titles.xc3?.installed){guiding=choosing=true;step=1;if(page==='detail'&&selected==='xc3'&&!Menu.isOpen())show('guide');} // it has just arrived: the rest of the guide
    if(choosing&&titles.xc3?.video&&!starter.dlss){choosing=false;const best=starter.presets.find(p=>p.recommended);if(best&&!chosen(best,titles.xc3.video))queueMicrotask(()=>pickPreset(best.id));}
    if(page==='detail'&&m.titles&&!Menu.isOpen()){
      if(panel==='settings')editing=cloneVideo(kept);
      render();
    }
    previousAction='';
  }
  window.chrome?.webview?.addEventListener('message',ev=>receive(typeof ev.data==='string'?JSON.parse(ev.data):ev.data));
  root.addEventListener('click',e=>{
    if(e.target===$('tr-update-modal')){closeUpdateModal();return;}
    const b=e.target.closest('button');
    if(page==='shelf'&&b?.id!=='tr-lang'&&b?.id!=='tr-update'&&!b?.closest('#tr-update-modal')&&Palco.skip())return;
    if(!b||b.disabled)return;
    if(b.dataset.game)openTitle(e.detail?displayed:b.dataset.game);
    else if(b.dataset.page!==undefined)show(b.dataset.page);
    else if(b.dataset.cat)showCat(+b.dataset.cat);
    else if(b.dataset.step){step=+b.dataset.step;render();}
    else if(b.dataset.preset)pickPreset(b.dataset.preset);
    else if(b.dataset.text)request('text',{id:'xc3',value:b.dataset.text});
    else if(b.dataset.opt)change(b.dataset.opt);
    else act(b.dataset.op,b);
  });
  root.addEventListener('pointermove',e=>{
    if(e.clientX===lastX&&e.clientY===lastY)return;
    lastX=e.clientX;lastY=e.clientY;
    if(pad){pad=false;hints();}
    if(page!=='shelf')return;
    if(!e.target.closest('[data-game]'))return;
    const id=ids[Palco.at(e.clientX,e.clientY)];
    if(id!==displayed)highlight(id);
  });
  shelf.addEventListener('pointerleave',()=>highlight(selected));
  shelf.addEventListener('focusin',e=>{if(e.target.dataset.game)highlight(e.target.dataset.game);});

  // ---------- Keyboard and controller ----------
  const stops=()=>panel?all(page3,'button:not(:disabled)').filter(b=>!b.closest('.cats3')||b.getAttribute('aria-current')):all($('tr-actions'),'button:not(:disabled)');
  function move(step,horizontal){
    if(page==='shelf'){choose(ids[(ids.indexOf(displayed)+3+step)%3]);return;}
    const at=document.activeElement, key=at?.dataset?.opt;
    if(horizontal&&panel==='settings'&&at?.closest('.cats3')){if(step>0)page3.querySelector('#tr-list button:not(:disabled)')?.focus();return;}
    if(horizontal&&key){
      const list=choices(key), i=list.indexOf(valueOf(key));
      if(key==='minimize'||isSwitch(key))selectValue(key,step>0?'1':'0');
      else if(i>=0&&list[i+step]!==undefined)selectValue(key,list[i+step]);
      return;
    }
    if(!horizontal&&at?.dataset?.cat){showCat(+at.dataset.cat+step);return;}
    const list=stops(), next=list[Math.min(list.length-1,Math.max(0,list.indexOf(at)+step))];
    next?.focus({preventScroll:true});next?.scrollIntoView({block:'nearest'});
  }
  function turn(by){
    if(page!=='detail')return;
    if(panel==='settings'){showCat(tab+by);return;}
    if(panel==='guide'){if(titles.xc3?.installed){step=Math.min(3,Math.max(1,step+by));if(step===2&&!hasNames(titles.xc3))step+=by;render();}return;}
    const list=pages(), next=list[(list.indexOf(panel)+by+list.length)%list.length];
    show(next);stops()[0]?.focus({preventScroll:true});
  }
  function confirm(){
    const b=document.activeElement;
    if(page==='shelf'){if(b?.id==='tr-lang')b.click();else if(!Palco.skip())openTitle(displayed);}
    else if(b?.closest('#trilogy')&&b.matches('button'))b.click();
    else stops()[0]?.click();
  }
  window.addEventListener('keydown',e=>{
    if(page==='xc2'||document.hidden||e.altKey||e.ctrlKey||e.metaKey)return;
    if(!$('tr-update-modal').hidden){if(e.key==='Escape'){e.preventDefault();e.stopImmediatePropagation();closeUpdateModal();}return;}
    if(pad){pad=false;hints();}
    if(e.key==='Tab')return;
    const prevent=()=>{e.preventDefault();e.stopImmediatePropagation();};
    if(page==='shelf'&&!e.key.startsWith('F')&&Palco.skip()){prevent();return;}
    if((e.key==='r'||e.key==='o')&&panel){prevent();$('tr-keys').querySelector(e.key==='r'?'[data-op=mae]':'[data-op=saveFolder]')?.click();return;}
    if(['q','e','PageUp','PageDown'].includes(e.key)){prevent();if(!e.repeat)turn(['q','PageUp'].includes(e.key)?-1:1);}
    else if(e.key.startsWith('Arrow')){prevent();move(['ArrowLeft','ArrowUp'].includes(e.key)?-1:1,['ArrowLeft','ArrowRight'].includes(e.key));}
    else if(e.key==='Escape'||e.key==='Backspace'){prevent();if(!e.repeat)back();}
    else if(e.key==='Enter'||e.key===' '){prevent();if(!e.repeat)confirm();}
    else if(e.key==='F5'){prevent();request();}
  },true);
  for(const type of ['dragenter','drop'])window.addEventListener(type,e=>{
    if(page==='xc2')return;
    e.preventDefault();e.stopImmediatePropagation();
    // the game's file, or a save, dropped on the guide
    if(type==='drop'&&panel==='guide'&&setups[selected]?.phase!=='run'&&step!==1&&e.dataTransfer?.files?.length)
      window.chrome?.webview?.postMessageWithAdditionalObjects?.(JSON.stringify({t:'drop',context:selected==='de'?'one':'three'}),[e.dataTransfer.files[0]]);
  },true);
  window.libraryRelease=gp=>{
    if(!guardPad)return false;
    if(gp?.buttons?.some(b=>b.pressed))return true;
    guardPad=false;lastHeld=[];return false;
  };
  window.libraryPad=gp=>{
    lastGp=gp||null;
    if(!gp){lastHeld=[];guardPad=false;return;}
    if(window.libraryRelease(gp)||root.classList.contains('in-game'))return;
    if(!$('tr-update-modal').hidden){if(gp.buttons[1]?.pressed){closeUpdateModal();guardPad=true;}return;}
    const push=i=>gp.buttons[i]?.pressed;
    const held=[push(14)||gp.axes[0]<-.58,push(15)||gp.axes[0]>.58,push(12)||gp.axes[1]<-.58,push(13)||gp.axes[1]>.58,push(0),push(1),push(4),push(5),push(3)];
    const t=performance.now();
    for(let i=0;i<held.length;i++){
      if(!held[i]||(lastHeld[i]&&(i>=4||t<nextMove)))continue;
      pad=true;hints();
      if(i<4)nextMove=t+230;
      if(Menu.isOpen()){
        if(i===2||i===3)Menu.step(i===2?-1:1);
        else if(i===4)Menu.choose();
        else if(i===5)Menu.close();
      }
      else if(i<4)move(i%2?1:-1,i<2);
      else if(i===8)$('tr-keys').querySelector('[data-op=mae],[data-op=saveFolder]')?.click();
      else if(i>=6)turn(i===6?-1:1);
      else if(i===4)confirm();
      else back();
      break;
    }
    lastHeld=held;
  };
  window.addEventListener('focus',()=>{if(page!=='xc2'&&!busy&&!panel)request();});
  window.__xc3={guide:n=>{guiding=true;step=n;show('guide');},show,cat:showCat,open:change,pick:selectValue,titles};
  view('shelf');hints();showLang();choose('xc2',false);request();
})();
