using Microsoft.Web.WebView2.Core;
using System.Text.Json;

namespace OPStudio;
sealed partial class Shell
{
    async Task WaitForPage()
    {
        for(int i=0;i<100;i++)
        {
            if(await view.CoreWebView2.ExecuteScriptAsync("!!document.querySelector('.page .panel')")=="true")return;
            await Task.Delay(100);
        }
        throw new TimeoutException("未能载入应用界面。"+await view.CoreWebView2.ExecuteScriptAsync("({state:document.readyState,err:window.err,body:document.body?.innerText.slice(0,140),url:location.href.slice(0,60),render:typeof render})"));
    }
    async Task DumpLayout()
    {
        var size=Commands.Get(Args,"--dump-size")?.Split('x');
        if(size?.Length==2)Size=new(int.Parse(size[0]),int.Parse(size[1]));
        await WaitForPage();
        var json=await view.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('h1,button,.panel')].map(e=>({name:e.innerText,bounds:e.getBoundingClientRect().toJSON()}))");
        File.WriteAllText(Commands.Get(Args,"--out")!,json);
        Close();
    }
    async Task InspectUi()
    {
        var core=view.CoreWebView2;
        async Task<string> Js(string js)=>await core.ExecuteScriptAsync(js);
        async Task Shot(string file)
        {
            using var stream=File.Create(Path.Combine(Home,file+".png"));
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
        }
        var checks=new List<string>();
        async Task Check(string title,string expression)
        {
            var value=await Js(expression);
            checks.Add(title+" "+value);
            File.WriteAllLines(Path.Combine(Home,"ui-checks.txt"),checks);
            if(value!="true")throw new InvalidOperationException(title+" "+value);
        }
        await WaitForPage();
        await Check("初次加载无异常","!window.err");
        await Js("go(0)");
        await Task.Delay(800);
        checks.Add(await Js("({title:document.querySelector('h1').innerText,art:[...document.images].map(i=>i.naturalWidth),err:window.err})"));
        await Shot("00-start");
        await Check("游戏库可见","document.querySelector('h1').innerText==='游戏库'");
        await Js("theme(0)");
        await Task.Delay(300);
        await Check("太阳月亮切换和图标","document.querySelectorAll('.themes button').length===1 && document.querySelector('.logo').naturalWidth>0");
        await Check("移除背景大卡片、侧栏开关和搜索框","!document.querySelector('.hero,.cosmos,#fold,aside,input[type=search]') && !!document.querySelector('#homeTools .scan-split')");
        await Shot("01-dark");
        await Js("document.querySelector('#homeTools > button').click()");
        await Task.Delay(310);
        await Check("显卡显示名说明和只读预览","D.open&&D.innerText.includes('设备 ID')");
        await Shot("01-gpu");
        // 通过实际按钮验证内联事件分派，拦截业务调用，不写注册表或触发安装。
        await Js("window.probeButton=selector=>{const original=postWorkbench;let result;try{postWorkbench=(action,data)=>result={action,...data};D.querySelector(selector).click();return result}finally{postWorkbench=original}}");
        await Check("模拟显卡改名和还原按钮","(()=>{let before=model.cards;try{model.cards=[{slot:'0001',original:'NVIDIA P106',current:'NVIDIA P106',backed:true}];gpuDialog();D.querySelector('.gpu-card button').click();D.querySelector('.gpu-presets button').click();let a=probeButton('.primary');gpuDialog();D.querySelector('.gpu-card button:last-child').click();let b=probeButton('.primary');return a.action==='gpuAlias'&&a.slot==='0001'&&a.choice===0&&b.choice===-1&&!window.err}finally{model.cards=before}})()");
        await Js("D.close()");

        await Js("window.samples=[];window.tick=performance.now();requestAnimationFrame(function frame(t){samples.push(t);if(t-tick<900)requestAnimationFrame(frame)});document.querySelector('#switchTheme').click()");
        await Task.Delay(170);
        checks.Add("扩散动画 "+await Js("document.getAnimations().filter(a=>a.effect?.pseudoElement?.startsWith(\"::view-transition\")).map(a=>[a.effect?.pseudoElement,a.effect?.getTiming().duration,a.currentTime])"));
        await Shot("02-transition");
        await Task.Delay(880);
        checks.Add("采样 "+await Js("({reduced:minimal.matches,frames:samples.length,duration:samples.at(-1)-samples[0],longestGap:Math.max(...samples.slice(1).map((v,i)=>v-samples[i]))})"));
        await Check("浅色主题","document.body.dataset.theme==='light'");
        await Shot("03-light");
        await Js("document.querySelector('.scan-split button:last-child').click()");
        await Task.Delay(380);
        await Check("分盘菜单在视窗内","menu.getBoundingClientRect().bottom<=innerHeight && menu.getBoundingClientRect().right<=innerWidth && menu.querySelectorAll('button').length===model.drives.length+2");
        await Shot("03-scan");
        await Js("document.dispatchEvent(new KeyboardEvent('keydown',{key:'End'}))");
        await Check("键盘可跳至指定文件夹","document.activeElement===menu.querySelector('button:last-child')");
        await Js("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
        await Check("收起菜单并归还焦点","!menu && document.activeElement===document.querySelector('.scan-split button:last-child')");
        if(Directory.Exists(Path.Combine(Home,"TestLibrary")))
        {
            await Js("document.querySelector('.scan-split button').click()");
            for(int i=0;i<80;i++)
            {
                if(await Js("!!document.querySelector('.scans img') && [...document.querySelectorAll('.scans img')].every(i=>i.naturalWidth>0) && document.querySelectorAll('.scans img').length===model.candidates.length")=="true")break;
                await Task.Delay(100);
            }
            await Check("扫描识别和图标","model.candidates.length>=2&&document.querySelectorAll('.scans img').length===model.candidates.length&&[...document.querySelectorAll('.scans img')].every(i=>i.naturalWidth>0)");
            await Js("selectAll()");
            await Shot("03-results");
            await Js("addChecked()");
            await Task.Delay(850);
            await Check("批量加入图标游戏库","model.games.length>=2&&document.querySelectorAll('.row img').length>=2");
            await Check("页头预览按钮与当前游戏配置同步","document.querySelector('#homeTools').innerText.includes('预览并安装') && document.querySelector('.config-title span').innerText===model.games[model.selected].name");
            await Shot("03-games");
            await Js("document.querySelector('#script').click()");
            await Task.Delay(300);
            await Check("脚本菜单可见","document.querySelectorAll('.drop-menu button').length>=3");
            await Shot("03-menu");
            await Js("hideMenu()");
        }
        await Js("go(0)");
        await Js("theme(0,document.querySelector('#switchTheme'));theme(1,document.querySelector('#switchTheme'));theme(0,document.querySelector('#switchTheme'))");
        await Task.Delay(880);
        await Check("快速连续切换","document.body.dataset.theme==='dark'");
        await Js("document.querySelectorAll('.nav-item')[1].click()");
        await Task.Delay(90);
        checks.Add("进场动画 "+await Js("document.getAnimations().map(a=>a.effect?.getTiming().duration)"));
        await Task.Delay(520);await Shot("04-resources");
        await Check("资源页不再提供软件更新","!document.querySelector('#software')&&!document.querySelector('.page').innerText.includes('检查更新')");
        await Js("go(5)");
        await Task.Delay(580);
        await Check("设置包含软件更新和版本记录","!!document.querySelector('#software')&&document.querySelector('#software').innerText.includes('检查更新')&&document.querySelectorAll('#changelog details').length>=2");
        await Shot("05-settings");
        await Js("document.querySelectorAll('#changelog summary')[1].click()");
        await Task.Delay(180);
        await Check("展开上一版日志","document.querySelectorAll('#changelog details')[1].open");
        await Shot("05-history");
        await Check("动画默认开启且无关闭入口","enabled()===!minimal.matches&&!document.querySelector('#motion')&&!document.body.innerText.includes('关闭动画')");
        await Js("go(1)");
        await Check("云端下载与双档入口","!document.body.innerText.includes('导入资源')&&document.body.innerText.includes('FSR4Lite 默认档')&&document.body.innerText.includes('FSR4Lite 关闭伪 DLSS5')");
        await Js("busyDialog({downloading:true,canCancel:true});D.querySelector('h2').textContent='正在下载 Master 加强版';downloadProgress({progress:64,current:760930082,total:1188953253,speed:28500000})");
        await Task.Delay(380);await Shot("05-progress");
        await Check("进度和速度显示","document.querySelector('#percent').textContent==='64%'&&document.querySelector('#rate').textContent.includes('MB/s')");
        await Js("downloadProgress({progress:99,verifying:true,current:50,total:50})");
        await Check("校验阶段不提前显示完成","!document.querySelector('#percent').textContent.includes('100%')");
        await Js("downloadProgress({progress:100,complete:true,current:50,total:50})");
        await Check("完成阶段不可误暂停","document.querySelector('#percent').textContent.includes('100%')&&!D.querySelector('button')");
        await Js("waiting=false;D.close()");
        if(await Js("!!document.querySelector('.discard')")=="true"){
            await Js("document.querySelector('.discard').click()");
            await Task.Delay(320);await Shot("05-remove");
            await Check("移除确认按钮分派","(()=>{const m=probeButton('.danger');return m.action==='removeCache'&&m.hash.length===64&&!!m.id})()");
            await Check("移除前确认","D.innerText.includes('保留')&&D.innerText.includes('重新下载')");
            await Js("D.close()");
        }
        await Js("model.latest=model.version;updateResult('current')");
        await Check("同版检查解释无需下载","D.open&&D.innerText.includes('无需下载')&&D.innerText.includes('云端版本')&&!D.querySelector('.primary')");
        await Js("D.close();model.latest='0.3.3';updateResult('paused')");
        await Check("暂停后可继续下载正确版本","(()=>{const m=probeButton('.primary');return m.action==='update'&&m.version==='0.3.3'})()");
        await Js("D.close();model.latest=model.version");
        await Js("window.beforeCloud={...model};cloud({latest:'0.3.3',upgrade:true,notes:'测试版本，验证自动更新通知与确认流程。',installerBytes:46129152,packs:model.packs})");
        await Task.Delay(480);
        await Check("更新弹窗和稍后提醒","D.open&&!!D.querySelector('#upgrade')&&D.innerText.includes('下载并重启')");
        await Shot("05-update");
        await Check("更新并重启按钮分派到目标版本","(()=>{const m=probeButton('#upgrade .primary');return m.action==='update'&&m.version==='0.3.3'&&!window.err})()");
        await Js("D.querySelector('button').click();cloud({latest:'0.3.3',upgrade:true,installerBytes:46129152,packs:model.packs})");
        await Check("本次启动不重复打扰","!D.open");
        await Js("model=window.beforeCloud;theme(0)");
        foreach(int width in new[]{1200,980,830})
        {
            ClientSize=new(width,720);
            await Task.Delay(140);
            for(int i=5;i>=0;i--)
            {
                await Js($"document.querySelectorAll('.nav-item')[{i}].click()");
                await Task.Delay(80);
                await Check($"宽度 {width} 页面 {i}","!window.err && document.querySelector(\x27h1\x27).innerText===pages[page] && !!document.querySelector(\x27.page .panel\x27) && document.body.scrollWidth<=innerWidth+1");
            }
        }
        await Task.Delay(650);await Shot("06-narrow");
        await Check("窄窗口操作按钮无重叠","document.querySelector('#homeTools').getBoundingClientRect().right<=innerWidth && document.querySelector('#homeTools').getBoundingClientRect().left>document.querySelector('.page-bar-title').getBoundingClientRect().right");
        await Js("win('max')");
        await Task.Delay(420);
        await Check("无边框最大化","document.body.classList.contains('maximized')");
        await Js("win('max')");
        await Task.Delay(420);
        await Check("恢复窗口","!document.body.classList.contains('maximized')");
        if(games.Count>0)
        {
            await Js("document.querySelectorAll('.row')[0].click()");
            await Task.Delay(300);
            if(engine.Status(games[0].Exe)==null&&File.Exists(engine.Zip(assets[games[0].Pack])))
            {
                await Js("document.querySelector('#homeTools > button:last-child').click()");
                for(int i=0;i<160;i++)
                {
                    if(await Js("!!document.querySelector('#manifest')")=="true")break;
                    await Task.Delay(100);
                }
                await Check("替换预览","!!document.querySelector('#manifest')");
                await Shot("07-preview");
                await Js("D.close()");
            }
        }
        File.WriteAllLines(Path.Combine(Home,"ui-checks.txt"),checks.Append("完成"));
        Close();
    }
}
