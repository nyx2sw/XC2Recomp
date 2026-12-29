/* The living picture behind the launcher and the time that moves it.
   One shader draws the three key arts, untouched, over one horizon: grass bends and clouds drift where the art already has
   grass and clouds. Each title adds only its own motif: a ring of light, floating diamonds, a flame. */
const FRAG=`#version 300 es
precision highp float;
uniform vec2 R;uniform float t,edge,cutA,cutB,home1,home2,home3,page,wipe2,wipe3,enter,flameY,flameH,flameP;uniform vec3 W,A;uniform vec2 M;uniform float dawn,zoom,soft,line,calm;
uniform sampler2D a1,a2,a3;out vec4 o;
float h1(vec2 p){p=fract(p*vec2(123.34,456.21));p+=dot(p,p+45.32);return fract(p.x*p.y);}
float ns(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.-2.*f);return mix(mix(h1(i),h1(i+vec2(1,0)),f.x),mix(h1(i+vec2(0,1)),h1(i+vec2(1,1)),f.x),f.y);}
float fbm(vec2 p){float s=0.,a=.5;for(int i=0;i<4;i++){s+=a*ns(p);p=p*2.03+7.1;a*=.5;}return s;}
vec3 lum(vec3 c){return vec3(dot(c,vec3(.299,.587,.114)));}
vec3 T(int i,vec2 u,float b){return i==0?texture(a1,u,b).rgb:i==1?texture(a2,u,b).rgb:texture(a3,u,b).rgb;}
float cld(vec3 c){float mx=max(c.r,max(c.g,c.b)),mn=min(c.r,min(c.g,c.b));return smoothstep(.55,.82,mx)*(1.-smoothstep(.22,.50,(mx-mn)/max(mx,.01)));}
// the art, alive
vec3 art(int i,vec2 u,float hor){
  vec3 c=T(i,u,0.);
  vec3 s=T(i,u,3.);
  float grass=smoothstep(.02,.10,s.g-max(s.r,s.b))*smoothstep(hor-.03,hor+.04,u.y);
  float gust=fbm(vec2(u.x*5.-t*.55,u.y*9.+t*.06));
  float near=clamp((u.y-hor)/(1.-hor),0.,1.);
  vec2 off=vec2((gust-.45)*.010+sin(t*1.7+u.x*90.+u.y*40.)*.0011,(gust-.5)*.002)*(.25+near)*grass;
  vec3 g=T(i,u+off,0.);
  float same=smoothstep(.0,.06,g.g-max(g.r,g.b));
  c=mix(c,g,grass*same);c*=1.+grass*(gust-.45)*.34;
  // clouds: only bright, colourless sky moves, and it only ever borrows from bright, colourless sky, so nothing solid is dragged
  float up=1.-smoothstep(hor-.10,hor-.02,u.y),m0=cld(c)*up;
  if(m0<.01)return c;
  float far=0.;for(int k=0;k<8;k++){float an=float(k)*.7854;far+=cld(T(i,u+vec2(cos(an),sin(an))*.016,3.));}
  vec2 fl=vec2(-.026,.003)*(.6+ns(u*7.))*smoothstep(.55,1.,far/8.); // still beside anything solid, freer in open sky
  float p0=fract(t*.035),p1=fract(t*.035+.5);
  vec3 q0=T(i,u+fl*(p0-.5),0.),q1=T(i,u+fl*(p1-.5),0.);q0=mix(c,q0,cld(q0));q1=mix(c,q1,cld(q1));
  return mix(c,mix(q0,q1,abs(1.-2.*p0)),m0);
}
// floating diamonds of Alrest's menus
float gems(vec2 p,float sc,float sp,float sd){p=p/sc;p.y+=t*sp;p.x+=sin(t*.13+sd)*.3;vec2 i=floor(p),f=fract(p)-.5;float r=h1(i+sd);vec2 q=f-(vec2(h1(i+sd+3.),h1(i+sd+9.))-.5)*.5;
  float z=mix(.10,.27,h1(i+sd+17.));float d=abs(q.x)+abs(q.y)*.82;float tw=.55+.45*sin(t*(.6+r)+r*40.);float w=1.5/sc;
  return step(.52,r)*tw*(smoothstep(z,z-w,d)*.32+smoothstep(w*1.4,0.,abs(d-z))*.55);}
// sparks of Aionios
float sparks(vec2 p,float sc,float sp,float sd){p/=sc;p.y+=t*sp;p.x+=sin(p.y*1.7+sd)*.25+t*.12;vec2 i=floor(p),f=fract(p)-.5;float r=h1(i+sd);vec2 q=f-(vec2(h1(i+sd+2.),h1(i+sd+5.))-.5)*.7;
  q.x*=1.6;return step(.60,r)*smoothstep(.075*r+.02,0.,length(q))*(.5+.5*sin(t*5.*r+r*60.));}
vec4 flame(vec2 p,float x0,float y0,float len,float hh,float pw){
  float x=(p.x-x0)/len,y=(p.y-y0)/hh;if(x<-.02||abs(y)>1.3)return vec4(0);
  float n=fbm(vec2(p.x*.0040-t*.8,p.y*.03+t*.1)),st=fbm(vec2(p.x*.0028-t*1.3,p.y*.085-t*.12+9.)),n2=fbm(vec2(p.x*.009-t*1.7,p.y*.05));
  float ay=abs(y+(n-.5)*.22);float w=.86*(1.-x*.42)+(st-.5)*.55*(.35+x);float body=smoothstep(w,w*.18,ay)*smoothstep(1.02,.10,x+(st-.5)*.50);
  float q=clamp(body*(1.10-x*.75)+(st-.5)*.85,0.,1.2);
  vec3 c=mix(vec3(.30,.06,.16),vec3(.66,.13,.16),smoothstep(.05,.40,q));c=mix(c,vec3(.92,.27,.17),smoothstep(.40,.78,q));c=mix(c,vec3(1.,.50,.29),smoothstep(.80,1.05,q)*smoothstep(.75,.0,x));c=mix(c,vec3(1.,.80,.61),smoothstep(1.02,1.2,q+.10*(1.-x*6.))*smoothstep(.3,0.,x));
  return vec4(c,body*pw*.96);}
// the brush of light behind a chosen word, as on the title screen of the third game: it fades to both sides
vec4 brush(vec2 p,vec2 c,float len,float hh,float pw){float x=(p.x-c.x)/len,y=(p.y-c.y)/hh;float ax=abs(x);if(ax>1.2||abs(y)>1.5)return vec4(0);
  float st=fbm(vec2(p.x*.0024-t*.55,p.y*.075-t*.05)),n=fbm(vec2(p.x*.0045-t*.4,p.y*.03));
  float w=.80*(1.-ax*.45)+(st-.5)*.6;float body=smoothstep(w,w*.10,abs(y+(n-.5)*.3))*smoothstep(1.05,.05,ax+(st-.5)*.45);
  float q=clamp(body*(1.05-ax*.6)+(st-.5)*.8,0.,1.2);vec3 k=mix(vec3(.30,.05,.14),vec3(.70,.14,.15),smoothstep(.05,.45,q));k=mix(k,vec3(.95,.31,.19),smoothstep(.45,.85,q));k=mix(k,vec3(1.,.60,.38),smoothstep(.92,1.15,q));return vec4(k,body*pw);}
float ho(int i){return i==0?.625:i==1?.835:.665;}
// one world, whole: the art where it stands, its light, its motif
vec3 world(int i,vec2 p,float k){
  float L=i==0?0.:i==1?max(cutA,0.):max(cutB,0.),Rr=i==0?min(cutA,R.x):i==1?min(cutB,R.x):R.x;
  float hor=ho(i),asp=i==0?1.538:i==1?1.307:1.778,fx=i==0?.50:i==1?.494:.575,hs=i==0?1.08:i==1?1.24:1.05;
  float w=i==0?W.x:i==1?W.y:W.z,ab=i==0?A.x:i==1?A.y:A.z,hm=i==1?home2:i==2?home3:home1;
  vec2 c=vec2((L+Rr)*.5+edge*.12,R.y*.635);float H=R.y*hs*(1.+.03*w)*zoom;if(i==2){float half_=(Rr-L)*.5/(H*asp);fx=mix(.413+half_,.575,hm);c.x=mix((L+Rr)*.5,c.x,hm);}
  vec2 ch=i==1?vec2(R.x*.70,R.y*.822):vec2(R.x*(i==0?.66:.635),R.y*(i==0?.72:.70));float Hh=i==1?R.y*1.13:max(R.y*1.16,R.x*(i==0?1.12:1.21)/asp);
  c=mix(c,ch,hm);H=mix(H,Hh,hm);c+=M*k*(7.+5.*hm);
  vec2 u=(p-c)/(H*vec2(asp,1.))+vec2(fx,hor);
  // the field goes on below the picture: its own grass, turned over, soon lost in the dark
  float below=u.y;if(u.y>.985)u.y=max(1.97-u.y,hor+.02);
  vec3 col=art(i,clamp(u,vec2(.001),vec2(.999)),hor);
  vec3 ink=i==0?vec3(.015,.060,.085):i==1?vec3(.020,.055,.200):vec3(.028,.024,.150);
  if(i==1){vec3 sky=mix(vec3(.05,.13,.40),vec3(.15,.36,.78),clamp(p.y/R.y,0.,1.));float fade=smoothstep(.02,.24,u.x+.03*sin(p.y*.004));col=mix(col,sky,max((1.-fade)*hm,smoothstep(.045,.004,u.x)));}
  col=mix(col,col*vec3(.84,.92,1.),smoothstep(.72,1.,lum(col).r)*(i==2?1.:.5)); // keep the brightest cloud below paper white
  vec3 gr=lum(col);
  // the chosen world is in the sun, the others wait in the shade of a cloud
  vec3 shade=mix(gr,col,.80)*vec3(.50,.58,.72);col=mix(mix(shade,mix(gr,col,1.06),w),col,hm);
  col=mix(col,mix(gr,col,.42)*vec3(.80,.95,1.02),ab*.75);
  float y=p.y/R.y;col=mix(col,ink,smoothstep(.66,.97,y)*(1.-hm)*.93);col=mix(col,ink*.6,smoothstep(.13,0.,y)*.42);
  if(i!=1){col=mix(col,ink*1.4,hm*(1.-smoothstep(.0,.60,p.x/R.x))*.93);col=mix(col,ink,hm*smoothstep(.86,1.02,y)*.8);}
  if(i==1){col=mix(col,vec3(.07,.17,.50),hm*(1.-smoothstep(.05,.46,p.x/R.x))*.62);col=mix(col,vec3(.035,.085,.30),hm*smoothstep(.955,.99,below));}
  vec2 q=p/k;float mid=(L+Rr)*.5-edge*.60;
  float nearx=exp(-pow((p.x-mid)/(R.x*.17),2.));
  if(i==1){float m=max(w*.9*nearx,hm);float ed=mix(smoothstep(.40,.95,y),.35+.65*(1.-smoothstep(.2,.75,p.x/R.x)),hm);float g=gems(q,150.,.045,1.)+gems(q+40.,92.,.075,5.)*.8+gems(q,250.,.03,11.)*.8;col+=vec3(.52,.78,1.)*g*m*ed*mix(.50,.62,hm);}
  if(i==2){float m=max(w*nearx,hm);float s=sparks(q,58.,.55,2.)+sparks(q+31.,34.,.8,7.)*.7+sparks(q,96.,.4,13.);float ed=mix(smoothstep(.30,.9,y),.25+.75*(1.-smoothstep(.1,.8,p.x/R.x)),hm);col+=vec3(1.,.42,.18)*s*m*ed*1.25;
    vec4 f=brush(p,vec2(mid,R.y*.872),R.x*.205,50.*k,w*(1.-hm));col=mix(col,f.rgb,f.a);}
  if(i==0){vec2 z=(p-vec2(mid,R.y*.868))/k;float rr=length(z),an=atan(z.y,z.x);float seg=smoothstep(.02,.06,abs(fract(an/6.2832*6.+t*.02)-.5)-.04);float ln=smoothstep(1.4,.2,abs(rr-104.))*seg+smoothstep(1.,.1,abs(rr-112.))*.5+smoothstep(3.,0.,abs(rr-122.))*step(.86,fract(an/6.2832*48.-t*.03))*.6;col+=vec3(.55,.93,1.)*ln*w*.55*smoothstep(150.,40.,abs(z.y)+20.);
    float mo=sparks(q,74.,.18,21.)+sparks(q,120.,.12,4.);col+=vec3(.7,1.,.95)*mo*w*.5;}
  // behind a page of its menus: Alrest's own blue with the art showing through it, the dimmed field of Bionis, and the night of Aionios
  if(page>0.&&hm>0.){float g=lum(col).r;vec3 b;
    if(i==1){b=mix(vec3(.05,.12,.37),mix(vec3(.09,.25,.56),vec3(.17,.40,.81),smoothstep(.40,.80,y)),smoothstep(0.,.42,y));b=mix(b,vec3(.36,.58,.90),smoothstep(.78,1.,y));vec3 so=g<.5?b-(1.-2.*g)*b*(1.-b):b+(2.*g-1.)*(sqrt(b)-b);b=mix(b,so,.75);
      vec2 z=abs(fract(q/124.)-.5);b+=smoothstep(.009,.003,abs(z.x+z.y-.5))*.05;}
    else if(i==0)b=mix(vec3(g),col,.72)*mix(vec3(.50,.49,.46),vec3(.34,.33,.31),smoothstep(.55,1.,y)); // Bionis stays in sight behind its brown menus, only dimmer
    else b=mix(mix(vec3(g),col,.75)*.46,mix(vec3(.024,.024,.125),vec3(.040,.040,.22),y),.76);
    col=mix(col,b,page*hm);}
  return col;}
void main(){
  vec2 p=vec2(gl_FragCoord.x,R.y-gl_FragCoord.y);float k=R.y/800.,y=p.y/R.y;float sl=edge*(1.-2.*y);
  // no line between the worlds: one thins out into the next, unevenly, as weather does
  float wv=(fbm(vec2(p.x*.0035,p.y*.0055)/k+vec2(t*.018,-t*.01))-.47)*soft*1.5;
  float tight=mix(1.,.52,smoothstep(.40,.52,y)*smoothstep(.84,.76,y)*(1.-max(home1,max(home2,home3))));tight=mix(1.,tight,calm);wv*=tight*tight*calm; // narrower where people stand, so nobody is left half gone
  float da=p.x-(cutA+sl)+wv,db=p.x-(cutB+sl)+wv;float ba=smoothstep(-soft*tight*.75,soft*tight,da),bb=smoothstep(-soft*tight,soft*tight,db);
  vec3 col=vec3(0);if(ba<1.)col=world(0,p,k);if(ba>0.&&bb<1.)col=mix(col,world(1,p,k),ba);if(bb>0.)col=mix(col,world(2,p,k),bb);
  // haze where they meet
  float on=1.-max(home1,max(home2,home3));float seam=max(4.*ba*(1.-ba),4.*bb*(1.-bb))*on;col=mix(col,mix(vec3(.60,.72,.86),col,.55),seam*.30*smoothstep(.75,.35,y)*fbm(p/k*.006+vec2(-t*.03,3.)));
  // the mark between worlds: one thread of light on the diagonal, gone before it reaches either end, a little clearer beside the chosen one
  if(line>0.){float n=smoothstep(.0,.30,y)*smoothstep(.96,.62,y);float e1=abs(p.x-(cutA+sl))/k,e2=abs(p.x-(cutB+sl))/k;float l1=smoothstep(1.25,.35,e1)+.10*exp(-e1*e1/60.),l2=smoothstep(1.25,.35,e2)+.10*exp(-e2*e2/60.);
    col+=vec3(.92,.96,1.)*(l1*mix(.45,1.,max(W.x,W.y))+l2*mix(.45,1.,max(W.y,W.z)))*n*line*on*(1.-col*.35);}
  // daybreak: night and mist, then the light walks across the field
  if(dawn<1.){float x=p.x/R.x;float n=fbm(p/k*vec2(.0030,.0060)+vec2(-t*.05,t*.01)),m=fbm(p/k*vec2(.0018,.0050)+vec2(t*.09,5.));
    float fr=dawn*2.05-.42;float lit=smoothstep(fr+.30,fr-.22,x+(n-.5)*.45+(y-.5)*.10);
    vec3 l=lum(col);vec3 night=l*vec3(.10,.17,.34)+vec3(.006,.014,.040);
    float mist=exp(-pow((y-.60)/.17,2.))*(.35+m)*(1.-smoothstep(.55,1.,dawn));night+=vec3(.12,.19,.33)*mist*.55;
    float front=exp(-pow((x+(n-.5)*.45+(y-.5)*.10-fr+.02)/.15,2.))*smoothstep(0.,.12,dawn)*smoothstep(1.,.8,dawn);
    col=mix(night,col+vec3(.30,.38,.48)*mist*.35,lit);col+=(l*.9+.10)*vec3(1.,.80,.52)*front*.60*smoothstep(1.,.45,y);}
  if(wipe2>0.&&wipe2<1.){vec2 q=(p-R*.5)/(118.*k);vec2 g=vec2(q.x+q.y,q.x-q.y)*.5;vec2 id=floor(g),f=abs(fract(g)-.5);float dl=length((id.x+id.y)*vec2(1.)+vec2(0.,id.x-id.y))*.045;float z=clamp(wipe2*2.1-dl,0.,1.);float grow=smoothstep(0.,.45,z),gone=smoothstep(.45,1.,z);
    float m=step(max(f.x,f.y),.5*grow)*(1.-step(max(f.x,f.y),.5*gone));float rim=smoothstep(.05,.0,abs(max(f.x,f.y)-.5*mix(grow,gone,step(.45,z))));vec3 bc=mix(vec3(.16,.33,.80),vec3(.42,.68,1.),h1(id));col=mix(col,bc,m*.94);col+=vec3(.8,.92,1.)*rim*step(.01,z)*step(z,.99)*.5;}
  // entering Aionios: the flame crosses the screen
  if(wipe3>0.&&wipe3<1.){float x=p.x/R.x;float n=fbm(vec2(p.x*.0032-t*2.2,p.y*.012)),n2=fbm(vec2(p.x*.009-t*4.,p.y*.035));float fr=wipe3*2.6-.55;float st=fbm(vec2(p.x*.0011-t*1.6,p.y*.026));float a=smoothstep(fr+.10,fr-.22,x+(n-.5)*.55)*smoothstep(fr-1.05,fr-.50,x+(st-.5)*.7);
    float front=smoothstep(.55,0.,abs(x+(n-.5)*.5-fr+.14));float q=clamp(st*1.30-.16+front*.17,0.,1.);
    vec3 fc=mix(vec3(.16,.03,.10),vec3(.55,.09,.13),smoothstep(.15,.42,q));fc=mix(fc,vec3(.88,.22,.13),smoothstep(.38,.66,q));fc=mix(fc,vec3(1.,.50,.27),smoothstep(.66,.90,q));fc=mix(fc,vec3(1.,.80,.60),smoothstep(.98,1.16,q+front*.10));col=mix(col,fc,a*.98);col+=vec3(1.,.5,.25)*(sparks(p/k,30.,1.6,31.)+sparks(p/k,52.,1.1,37.))*a;}
  if(flameP>0.){vec4 f=flame(p,-10.*k,flameY,flameH*6.6,flameH,flameP*home3);col=mix(col,f.rgb,f.a);}
  col*=enter;col+=(h1(p+fract(t))-.5)/255.;o=vec4(col,1.);
}`;
// ---------- The stage: time, weight and what the menus ask of it ----------
const Palco=(()=>{
  const cv=document.getElementById('palco'),still=matchMedia('(prefers-reduced-motion: reduce)');
  const clamp=(x,a=0,b=1)=>Math.min(b,Math.max(a,x)),mix=(a,b,k)=>a+(b-a)*k,out=x=>1-Math.pow(1-clamp(x),4),io=x=>{x=clamp(x);return x<.5?8*x**4:1-Math.pow(-2*x+2,4)/2;};
  const REST=[[.43,.715],[.295,.705],[.275,.545]],DAY=4.2; // where the two diagonals rest for each choice
  const S={sel:1,open:-1,at:-9,closing:0,start:0,cut:[...REST[1]],v:[0,0],w:[0,1,0],m:[0,0],mt:[0,0],absent:[0,0,0],page:0,wantPage:0,sleep:false,fy:null,fh:null,level:0,card:'',touch:0};
  let g,prog,u={},last=0,ready=false,clock=()=>performance.now()/1000;
  const l=n=>u[n]??=g.getUniformLocation(prog,n);
  function gl(){
    g=cv.getContext('webgl2',{antialias:false,alpha:false,powerPreference:'low-power'});if(!g)throw new Error('sem WebGL2');
    const sh=(k,src)=>{const x=g.createShader(k);g.shaderSource(x,src);g.compileShader(x);if(!g.getShaderParameter(x,g.COMPILE_STATUS))throw new Error(g.getShaderInfoLog(x));return x;};
    prog=g.createProgram();g.attachShader(prog,sh(g.VERTEX_SHADER,'#version 300 es\nvoid main(){vec2 v=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(v*2.-1.,0,1);}'));g.attachShader(prog,sh(g.FRAGMENT_SHADER,FRAG));g.linkProgram(prog);
    if(!g.getProgramParameter(prog,g.LINK_STATUS))throw new Error('programa');g.useProgram(prog);u={};
    const name=(()=>{const e=g.getExtension('WEBGL_debug_renderer_info');return e?String(g.getParameter(e.UNMASKED_RENDERER_WEBGL)):'';})();S.card=name;
    if(/SwiftShader|Basic Render|llvmpipe|softpipe/i.test(name))throw new Error('sem placa de video: '+name); // drawn by the processor it would only be a burden
    if(/Intel|Radeon\(TM\) (Graphics|R[2-7]|Vega)|Vega \d+ Graphics|Mali|Adreno/i.test(name))S.level=Math.max(S.level,1);
    // the pictures are kept whole, and taken one at a time; only on a modest card with a small screen are they brought to what that screen can show
    const tall=S.level?Math.max(1080,Math.ceil(screen.height*(devicePixelRatio||1)*1.6)):1e5;
    const put=async i=>{let im=await createImageBitmap(await(await fetch('/covers/'+i+'.jpg')).blob());if(!g)return;
      if(im.height>tall*1.1){const small=await createImageBitmap(im,{resizeWidth:Math.round(im.width*tall/im.height),resizeHeight:tall,resizeQuality:'high'});im.close();im=small;}
      const x=g.createTexture();g.activeTexture(g.TEXTURE0+i-1);g.bindTexture(g.TEXTURE_2D,x);g.texImage2D(g.TEXTURE_2D,0,g.RGBA8,g.RGBA,g.UNSIGNED_BYTE,im);g.generateMipmap(g.TEXTURE_2D);
      for(const[k,v]of[[g.TEXTURE_MIN_FILTER,g.LINEAR_MIPMAP_LINEAR],[g.TEXTURE_WRAP_S,g.CLAMP_TO_EDGE],[g.TEXTURE_WRAP_T,g.CLAMP_TO_EDGE]])g.texParameteri(g.TEXTURE_2D,k,v);g.uniform1i(l('a'+i),i-1);im.close();};
    return put(1).then(()=>put(2)).then(()=>put(3));
  }
  // how much is drawn, from everything down to a still picture; the next one is taken only when this machine cannot keep up
  const LEVELS=[{scale:1,px:3.7e6,pace:60},{scale:1,px:2.1e6,pace:60},{scale:.8,px:1.3e6,pace:60},{scale:.66,px:.9e6,pace:30}];
  let rem=16;
  function size(){rem=parseFloat(getComputedStyle(document.documentElement).fontSize);const L=LEVELS[S.level];let d=Math.min(devicePixelRatio||1,2)*L.scale;const px=innerWidth*innerHeight*d*d;if(px>L.px)d*=Math.sqrt(L.px/px);cv.width=Math.round(innerWidth*d);cv.height=Math.round(innerHeight*d);last=0;}
  function draw(v){g.viewport(0,0,cv.width,cv.height);g.uniform2f(l('R'),cv.width,cv.height);for(const k in v){const x=v[k];typeof x==='number'?g.uniform1f(l(k),x):x.length===2?g.uniform2f(l(k),...x):g.uniform3f(l(k),...x);}g.drawArrays(g.TRIANGLES,0,3);}
  const flat=()=>{document.body.classList.add('flat');};
  // the page is only touched where something changed: most frames change nothing but the picture
  const kept=new WeakMap(),set=(x,k,v)=>{let m=kept.get(x);if(!m)kept.set(x,m={});if(m[k]===v)return;m[k]=v;k[0]==='-'?x.style.setProperty(k,v):x.style[k]=v;};
  const COVERS=document.getElementById('tr-shelf');let NAMES=[];
  function frame(t,dt){
    const W=innerWidth,H=innerHeight,edge=Math.min(W*.05,H*.09),d=cv.width/W,calm=still.matches,intro=calm?99:t-S.start;
    const goal=REST[S.sel];
    if(calm){S.cut=[...goal];S.w=[0,1,2].map(i=>+(i===S.sel));}
    else{for(let n=0;n<4;n++){const h=dt/4;for(let i=0;i<2;i++){S.v[i]+=((goal[i]-S.cut[i])*95-S.v[i]*17)*h;S.cut[i]+=S.v[i]*h;}}
      for(let i=0;i<3;i++)S.w[i]+=((S.sel===i?1:0)-S.w[i])*(1-Math.exp(-dt*7));}
    for(let i=0;i<2;i++)S.m[i]+=((calm?0:S.mt[i])-S.m[i])*(1-Math.exp(-dt*3));
    S.page+=(S.wantPage-S.page)*(calm?1:1-Math.exp(-dt*9));
    let e=0,wipe=0;const op=S.open;
    if(op>=0){e=calm?+!S.closing:S.closing?1-(t-S.closing)/.75:(t-S.at)/1.0;wipe=S.closing||calm?0:clamp((t-S.at-.18)/1.25);if(S.closing&&e<=0){S.open=-1;S.closing=0;e=0;wipe=0;}}
    const go=io(e),h=[0,1,2].map(i=>op===i?go:0),soft=.062*W,far=edge+soft*2.2;let a=S.cut[0]*W,b=S.cut[1]*W;
    if(op===0){a=mix(a,W+far,go);b=mix(b,W+far*1.3,go);}if(op===1){a=mix(a,-far,go);b=mix(b,W+far,go);}if(op===2){a=mix(a,-far*1.3,go);b=mix(b,-far,go);}
    const mid=[a/2,(a+b)/2,(b+W)/2],come=[1.05,1.75,2.45],shelf=op<0||S.closing||go<.9;
    if(shelf){set(COVERS,'--cut-a',a.toFixed(1)+'px');set(COVERS,'--cut-b',b.toFixed(1)+'px');set(COVERS,'--edge',edge.toFixed(1)+'px');}
    if(shelf)NAMES.forEach((x,i)=>{const w=S.w[i],born=clamp((intro-come[i])/1.1),p=out(born)*(1-clamp(go*2.6));
      set(x,'transform',`translate(${(mid[i]-edge*.60).toFixed(1)}px,${(H-10.9*rem+(1-p)*1.1*rem).toFixed(1)}px)`);set(x,'opacity',(p*mix(.72,1,w)).toFixed(3));set(x,'filter',born<1?`blur(${((1-out(born))*.7*rem).toFixed(2)}px) brightness(${(1+(1-born)*.9).toFixed(2)})`:'');
      set(x.firstElementChild,'transform',`scale(${mix(.70,1,w).toFixed(3)})`);const y=x.lastElementChild;set(y,'opacity',(x.classList.contains('absent')?mix(.6,1,w):clamp(w*1.6-.6)).toFixed(3));set(y,'transform',`translateY(${((1-w)*.4*rem).toFixed(1)}px)`);});
    // the words of a title come in one after the other, once its motif has crossed the screen
    const since=calm?9:t-S.at,leave=S.closing?1-clamp((t-S.closing)/.28):1;
    if(op>=0||S.words)document.querySelectorAll('[data-come]').forEach(x=>{const p=op<0||(op===1)!==!!x.closest('#fit')?0:out((since-(+x.dataset.come))/.62)*leave;set(x,'opacity',p.toFixed(3));set(x,'transform',p>.999?'':`translateX(${((1-p)*-2.6*rem).toFixed(1)}px)`);});
    S.words=op>=0;
    let fp=0;const li=op===2&&!S.wantPage&&document.querySelector('#tr-actions li.on');
    if(li){const q=li.getBoundingClientRect(),big=li.classList.contains('big'),fy=q.top+q.height*(big?.40:.5),fh=(big?92:40)*rem/16,k=S.fy==null||calm?1:1-Math.exp(-dt*14);S.fy=mix(S.fy??fy,fy,k);S.fh=mix(S.fh??fh,fh,k);fp=clamp((since-1)/.5)*leave*(1-S.page);}
    if(!g)return;
    draw({t:(calm?3:t%3600)+20,edge:edge*d,cutA:a*d,cutB:b*d,W:S.w,A:S.absent,M:S.m,home1:h[0],home2:h[1],home3:h[2],page:S.page,wipe2:op===1?wipe:0,wipe3:op===2?wipe:0,enter:io(clamp(intro/1.1)*.5+.5)*clamp(intro/.5),
      dawn:op>=0?1:clamp((intro-.25)/3.1),zoom:mix(1.16,1,out(intro/4.2)),soft:soft*d,line:.50*clamp((intro-1.6)/1.6),calm:1,flameY:(S.fy||0)*d,flameH:(S.fh||1)*d,flameP:fp});
  }
  // The pace: about sixty a second on any screen, half of it when nobody has touched anything for a while, and a crawl behind
  // a page of settings or another window. Every picture skipped is power and heat saved.
  let vs=16.7,lastVs=0,count=0,gaps=[],drawn=0,said=false;
  function loop(ms){
    requestAnimationFrame(loop);if(!ready||document.hidden||S.sleep){lastVs=drawn=0;return;}if(S.rest&&clock()>S.rest)S.sleep=true;
    if(lastVs&&ms-lastVs>3)vs=Math.min(16.9,vs+(Math.min(ms-lastVs,18)-vs)*.05);lastVs=ms; // the beat of the screen, never mistaken for our own slowness
    const t=clock(),L=LEVELS[S.level],moving=t-S.start<5||S.open>=0&&t-S.at<3||S.closing||t-S.touch<8;
    let every=Math.max(1,Math.round(1000/L.pace/vs));if(S.wantPage&&S.page>.99||!document.hasFocus()&&!window.launcherPreview)every*=4;else if(!moving&&!S.closing)every*=2;
    if(++count<every)return;count=0;
    if(!NAMES.length)NAMES=[...document.querySelectorAll('.t')];
    frame(t,Math.min(.05,t-(last||t)));last=t;
    if(!said){said=true;window.chrome?.webview?.postMessage?.(JSON.stringify({t:'drawn',on:(g?'level '+S.level:'still')+', '+S.card}));}
    // judged only while something moves, over a second and a half or fifty pictures; a median, so one hiccup says nothing
    if(g&&moving&&t-S.start>1.5){if(drawn)gaps.push(ms-drawn);const all=gaps.reduce((x,y)=>x+y,0);if(gaps.length>=50||all>1500&&gaps.length>7){const m=gaps.sort((x,y)=>x-y)[gaps.length>>1],hoped=Math.max(17,every*vs);gaps=[];
      if(m>hoped*1.55){if(S.level===LEVELS.length-1){if(m>66)g.getExtension('WEBGL_lose_context')?.loseContext();}else{S.level=Math.min(LEVELS.length-1,S.level+(m>60?2:1));size();}}}}
    else gaps=[];
    drawn=ms;
  }
  addEventListener('resize',size);size();
  cv.addEventListener('webglcontextlost',e=>{e.preventDefault();g=null;flat();});
  let back=0;cv.addEventListener('webglcontextrestored',()=>{if(++back>3)return;gl().then(()=>document.body.classList.remove('flat')).catch(()=>{g=null;flat();});});
  for(const k of ['pointermove','pointerdown','keydown','wheel'])addEventListener(k,()=>{S.touch=clock();},{passive:true,capture:true});
  addEventListener('pointermove',e=>{S.mt=[-(e.clientX/innerWidth-.5),-(e.clientY/innerHeight-.5)*.6];},{passive:true});
  let p;try{p=gl();}catch(x){p=Promise.reject(x);}
  p.catch(x=>{g=null;S.why=String(x?.message||x);console.warn('palco: '+(x?.message||x));flat();}).then(()=>{S.start=clock();ready=true;requestAnimationFrame(loop);});
  return {
    choose(i){if(S.open<0)S.sel=i;S.touch=clock();},
    enter(i){S.sel=i;S.open=i;S.at=clock();S.closing=0;S.wantPage=0;S.fy=S.fh=null;},
    leave(){if(S.open<0||S.closing)return;S.closing=clock();S.wantPage=0;},
    page(on){S.wantPage=on?1:0;},
    absent(i,on){S.absent[i]=on?1:0;},
    // with the game open the picture settles for a moment and then rests, so it takes nothing from the game
    sleep(on){if(!!on===!!S.rest)return;S.rest=on?clock()+1.5:0;S.sleep=false;last=0;},
    // the first key or click during the daybreak only ends it
    skip(){const d=clock()-S.start;if(!ready||still.matches||S.open>=0||d>=DAY-.8)return false;S.start=clock()-DAY+.55;return true;},
    at(x,y){const e=Math.min(innerWidth*.05,innerHeight*.09)*(1-2*y/innerHeight);return x<S.cut[0]*innerWidth+e?0:x<S.cut[1]*innerWidth+e?1:2;},
    // the pictures came after the page: the day breaks now
    arrive(){if(g||!ready)return Promise.resolve(!!g);ready=false;
      return Promise.resolve().then(gl).then(()=>{document.body.classList.remove('flat');S.why='';S.start=clock();last=0;return true;}).catch(x=>{g=null;S.why=String(x?.message||x);flat();return false;}).finally(()=>{ready=true;});},
    S,frame,get ready(){return ready;},set clock(f){clock=f;}
  };
})();
