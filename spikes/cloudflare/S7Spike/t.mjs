const B=process.env.B||"http://localhost:8797";
const ev=[]; const ac=new AbortController();
fetch(B+"/s7/hub/acct/events",{signal:ac.signal}).then(async r=>{const rd=r.body.getReader();const d=new TextDecoder();for(;;){const {value,done}=await rd.read();if(done)break;ev.push(d.decode(value));}}).catch(()=>{});
await new Promise(r=>setTimeout(r,1000));
async function run(id,n){const t=Date.now();const rs=await Promise.all(Array.from({length:n},(_,i)=>fetch(`${B}/s7/stream/${id}/${process.env.A||"push"}`,{method:"POST",body:"p"+i}).then(async r=>r.status+":"+(await r.text()))));
 const bad=rs.filter(x=>!x.startsWith("200"));
 console.log(id,"ms",Date.now()-t,"ok",rs.length-bad.length,"failed",bad.length);
 console.log(await (await fetch(`${B}/s7/check/${id}`)).text());}
console.log("variant",process.env.A||"push");await run(process.env.A?"l50":"s50",50);
await Promise.all([run((process.env.A?"lx":"x"),25),run((process.env.A?"ly":"y"),25)]);
console.log("sse events:",ev.join("").split("data:").length-1);
console.log(await (await fetch(B+"/s7/stream/lz/lease")).text());
console.log(await (await fetch(B+"/s7/stream/lz/state")).text());
await new Promise(r=>setTimeout(r,6000));
console.log(await (await fetch(B+"/s7/alarm")).text());
console.log(await (await fetch(B+"/s7/stream/lz/state")).text());
ac.abort();process.exit(0);
