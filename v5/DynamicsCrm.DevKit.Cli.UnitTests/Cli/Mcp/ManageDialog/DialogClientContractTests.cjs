// Run with node --test DialogClientContractTests.cjs. Only execute our packaged example, never server-supplied scripts.
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const guide = fs.readFileSync(path.join(__dirname, "../../../../DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/instructions_for_dialogxml.md"),"utf8");
const example = /`{3}javascript\r?\n([\s\S]+?)\r?\n`{3}/.exec(guide);
assert.ok(example);
function load(openDialog) {
    const sandbox = { Xrm:{Navigation:{openDialog}} };
    vm.runInNewContext(example[1], sandbox, {timeout:1000});
    return sandbox.AllReject;
}
function context(value,missing=false) {
    const state={closed:0,errors:0,value:"old"};
    const form={
        getAttribute:id=>id==="all_reason"?{getValue:()=>value}:missing?null:{setValue:v=>state.value=v},
        ui:{close:()=>state.closed++,setFormNotification:()=>state.errors++}
    };
    return {state,getFormContext:()=>form};
}
for(const text of ["","  ","x".repeat(501)]) test("rejects invalid length "+text.length,()=>{
    const c=context(text);
    load().confirm(c);
    assert.equal(c.state.closed,0);
    assert.equal(c.state.errors,1);
});
for(const text of ["x".repeat(500)," Lý do & 🧑 "]) test("returns trimmed text once "+text.length,()=>{
    const c=context(text), client=load();
    client.confirm(c); client.confirm(c);
    assert.equal(c.state.value,text.trim());
    assert.equal(c.state.closed,1);
});
test("cancel clears output",()=>{
    const c=context("ignore");
    load().cancel(c);
    assert.equal(c.state.value,null);
    assert.equal(c.state.closed,1);
});
test("missing output",()=>assert.throws(()=>load().confirm(context("valid",true)),/output/));
test("unsupported client",async()=>assert.rejects(load().open(),/unavailable/));
test("X close",async()=>assert.equal(await load(async()=>undefined).open(),null));
test("rejection",async()=>assert.rejects(load(async()=>{throw Error("denied")}).open(),/denied/));
test("older promise cannot return a stale value",async()=>{
    let finish;
    let n=0;
    const client=load(async()=>++n===1?new Promise(resolve=>finish=resolve):{parameters:{all_output_reason:"new"}});
    const old=client.open();
    assert.equal(await client.open(),"new");
    finish({parameters:{all_output_reason:"old"}});
    assert.equal(await old,null);
});
function wizard() {
    const sandbox = {};
    const blocks = [...guide.matchAll(/`{3}javascript\r?\n([\s\S]+?)\r?\n`{3}/g)];
    vm.runInNewContext(blocks[1][1], sandbox, {timeout:1000});
    return sandbox.DialogSteps;
}
test("assign me or user, back, cancel from either step",()=>{
    const a=wizard(), trace=[];
    const ctx={getFormContext:()=>({ui:{moveTo:tab=>trace.push(tab),close:()=>trace.push("closed")},
        getAttribute:()=>({setValue:v=>trace.push(v)})})};
    a.finish(ctx,"me"); a.finish(ctx,null);
    a.move(ctx,"tab_owner"); a.move(ctx,"tab_main"); a.move(ctx,"tab_owner");
    a.finish(ctx,"selected"); a.finish(ctx,null);
    assert.deepEqual(trace,["me","closed",null,"closed","tab_owner","tab_main","tab_owner","selected","closed",null,"closed"]);
    assert.throws(()=>a.move(ctx,"tab_other"));
});
test("dynamic initialization is ordered and idempotent",()=>{
    const a=wizard(), trace=[];
    const c={addOption:o=>trace.push(o.value)}, attr={setValue:v=>trace.push(v),addOnChange:()=>trace.push("bound")};
    for(let i=0;i<2;i++)a.init(c,attr,()=>{});
    assert.deepEqual(trace,[0,1,0,"bound"]);
});
for(const size of [0,1,2]) test("find user count "+size,async()=>{
    let progress=0;
    const id=await wizard().find({}, "O'Neil", async q=>{
        assert.ok(decodeURIComponent(q).includes("O''Neil"));
        return Array(size).fill({systemuserid:"user"});
    }, v=>progress+=v?1:-1);
    assert.equal(id,size===1?"user":null);
    assert.equal(progress,0);
});
test("find user ignores stale completion and clears progress on failure",async()=>{
    const a=wizard(),f={}; let resolve,progress=0;
    const busy=on=>progress+=on?1:-1;
    const old=a.find(f,"old",()=>new Promise(done=>resolve=done),busy);
    await assert.rejects(a.find(f,"new",async()=>{throw Error("offline")},busy));
    resolve([{systemuserid:"stale"}]);
    assert.equal(await old,null); assert.equal(progress,0);
});
