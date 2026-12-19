// Frequency-independent tests of the static preview's controls, run with Node; no browser or game.
'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const html=fs.readFileSync(path.join(__dirname,'../界面预览.html'),'utf8');
const nodes=new Map();
function element(){
  let e={style:{},attrs:{},children:[],textContent:'',hidden:false,offsetWidth:360,offsetHeight:158,
    offsetLeft:580,offsetTop:36,clientWidth:960,clientHeight:380,
    append(v){this.children.push(v)},replaceChildren(...vs){this.children=vs},
    click(){this.onclick?.()},setAttribute(k,v){this.attrs[k]=v},removeAttribute(k){if(k==='style')this.style={}},
    setPointerCapture(){},classList:{flags:new Set(),toggle(k,v){if(v)this.flags.add(k);else this.flags.delete(k)}}
  };return e;
}
for(const [,id] of html.matchAll(/\bid="([^"]+)"/g)){assert(!nodes.has(id),id);nodes.set(id,element())}
const get=s=>{assert(nodes.has(s),s);return nodes.get(s)};
const env={document:{getElementById:get,createElement:element},window:{}};
vm.runInNewContext(html.match(/<script>([\s\S]+)<\/script>/)[1],env,{timeout:1000});
const tabs=get('tabs').children;
assert.equal(tabs.length,8);
assert.equal(get('advice').textContent,'出击\n→ 右边 · 37血 · 花园幽灵鳗');
assert.equal(get('hand').children.filter(e=>e.className.includes('pick')).length,1);
for(const tab of tabs){tab.click();assert(get('advice').textContent);assert(get('bot').textContent);assert.equal(tabs.filter(b=>b.attrs['aria-pressed']==='true').length,1)}
assert(get('foe2').hidden);tabs[0].click();assert(!get('foe2').hidden);
assert.equal(get('bot').textContent,'准备挑衅+\n→ 左边 · 30血 · 花园幽灵鳗');
tabs[1].click();assert.equal(get('advice').textContent,'痛击\n→ 小啃兽');
tabs[2].click();assert.equal(get('bot').textContent,'准备痛击\n→ 缩小甲虫');
const key=k=>env.window.onkeydown({key:k,preventDefault(){}});
key('F10');assert.equal(get('bot').textContent,'等待继续');key('F10');
key('F8');assert(get('panel').classList.flags.has('shut'));key('F8');
key('F9');assert.match(get('pace').textContent,/等我打完/);key('F9');key('F9');assert.match(get('pace').textContent,/看牌配合/);
get('toggle').click();assert.equal(get('advice').textContent,'建议已关');
const grip=get('grip');grip.onpointerdown({clientX:589,clientY:45,pointerId:1});grip.onpointermove({clientX:123,clientY:190});
assert.equal(get('panel').style.left,'114px');grip.onpointerup();get('reset').click();assert(!get('panel').style.left);assert.equal(get('advice').textContent,'生存者');
key('F9');
get('auto').click();
assert.equal(get('auto').textContent,'我来操作');assert.equal(get('tag').textContent,'代打');
assert(get('pace').disabled);key('F9');assert.equal(get('pace').textContent,'自动协调');
get('toggle').click();assert.equal(get('auto').attrs['aria-pressed'],'true');
key('F10');assert.match(get('modeInfo').textContent,/两边都暂停/);
key('F8');get('auto').click();key('F8');assert.match(get('pace').textContent,/等我打完/);
assert.equal(get('tag').textContent,'建议');assert(!get('pace').disabled);
get('auto').click();get('reset').click();assert.equal(get('auto').textContent,'全自动');
for (const [id,n] of [['four',4],['three',3],['two',2]]) {
  get(id).click();
  assert.equal(get(id).attrs['aria-pressed'],'true');
  if(n===2)break;
  for (const tab of tabs) {
    tab.click();
    const lines=get('bot').textContent.split('\n');
    assert.equal(lines.length,n-1);
    lines.forEach((t,i)=>assert(t.startsWith((i+2)+'P ')&&!t.includes('undefined')));
    assert(get('grip').textContent.includes(n+' 人试用'));
  }
  get('auto').click();assert(get('grip').textContent.includes(n+' 人自动'));
  key('F10');assert.equal(get('bot').textContent.split('等待继续').length,n);
  get('auto').click();
}
console.log('OK 8 scenes x 2/3/4 seats, keyboard, fold, pace, advice, pause, auto, handback, drag, reset');
