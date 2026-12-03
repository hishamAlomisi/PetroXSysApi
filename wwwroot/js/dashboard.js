(() => {
    'use strict';
    const metrics = [
        ['sales', '#00a783', 'صافي أرصدة المبيعات'], ['cost', '#398ee0', 'تكلفة المواد المباعة'],
        ['stock', '#e3a021', 'قيمة أرصدة المخزون'], ['returns', '#916aca', 'قيمة مردود المبيعات'],
        ['customers', '#f16b53', 'أرصدة العملاء'], ['suppliers', '#e8a023', 'الأرصدة الدائنة للموردين'],
        ['income', '#14b1b8', 'صافي الإيرادات'], ['expense', '#8385d5', 'صافي المصروفات']
    ];
    const sections = [
        ['sales','Line','معدل المبيعات خلال الفترة المحددة (لتر)','dailySales'],
        ['tanks','Tanks','مستويات الخزانات (لتر)','fuelStocks'], ['pumps','Table','حالة العدادات والمضخات','pumps'],
        ['payments','Donut','حركة السيولة ووسائل الدفع','payments'], ['shifts','Table','أحدث الورديات','operations'],
        ['debts','Bars','أعمار الديون بحسب تاريخ الحركة','debtAges']
    ];
    const paths = {
        sales:'M2 4h3l3 12h10l3-9H6 M9 20h1 M17 20h1', cost:'M5 2h14v20H5z M8 5h8v4H8z M8 13h1m3 0h1m3 0h.2M8 17h1m3 0h1m3 0h.2',
        stock:'M12 2l9 5v10l-9 5-9-5V7z M3 7l9 5 9-5 M12 12v10', returns:'M3 4v6h6 M4 9a8 8 0 1 1 0 8',
        customers:'M16 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0 M3 21a9 9 0 0 1 18 0',
        suppliers:'M13 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0 M1 21a8 8 0 0 1 16 0 M16 9h6m-3-3 3 3-3 3',
        income:'M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0 M12 18V6m-5 5 5-5 5 5',
        expense:'M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0 M12 6v12m-5-5 5 5 5-5',
        fuel:'M3 21V3h11v18 M1 21h15 M6 6h5v5H6z M14 9h2v7a2 2 0 0 0 4 0V8l-3-4',
        bank:'M2 8l10-6 10 6H2z M5 10v8m5-8v8m4-8v8m5-8v8M2 21h20',
        wallet:'M3 6l14-3v3 M3 6h18v14H3z M21 11h-6v5h6',
        chart:'M2 21h20 M4 20v-8h3v8m3 0V8h3v12m3 0V3h3v17',
        calendar:'M3 5h18v16H3z M3 10h18 M7 2v6m10-6v6 M7 14h1m4 0h1m4 0h1',
        refresh:'M3 4v6h6 M4 9a8 8 0 1 1 0 8',
        sun:'M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0 M12 1v3m0 16v3M1 12h3m16 0h3M4 4l2 2m12 12 2 2M4 20l2-2M18 6l2-2',
        moon:'M20 15A9 9 0 0 1 9 3a9 9 0 1 0 11 12z'
    };
    function svg(tag, attrs) {
        const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
        for (const [key,value] of Object.entries(attrs)) node.setAttribute(key,value);
        return node;
    }
    function icon(kind) {
        const node = svg('svg',{viewBox:'0 0 24 24','aria-hidden':'true',fill:'none',stroke:'currentColor','stroke-width':1.8,'stroke-linecap':'round','stroke-linejoin':'round'});
        node.append(svg('path',{d:paths[kind] || paths.chart})); return node;
    }
    function defaults(data) {
        const result = (data.metrics || []).map((m,i) => ({...m, builtinKey:'metric:'+i, displayKind:'Card', description:m.note}));
        for (const [key,displayKind,title,field] of sections) {
            if (data[field] == null) continue;
            const points = data[field].map(p => {
                if (key === 'sales') return {label:p.date,value:p.liters};
                if (key === 'tanks') return {label:p.name,detail:p.materialName,capacity:p.capacity,value:p.liters};
                if (key === 'pumps') return {label:p.name,detail:[p.fuel,p.status].filter(Boolean).join(' • '),value:p.reading};
                if (key === 'shifts') return {label:p.title,detail:[p.subtitle,p.status].filter(Boolean).join(' • '),value:''};
                return {label:p.name,value:p.amount};
            });
            result.push({builtinKey:'section:'+key,displayKind,title,points,unit:key==='tanks'||key==='sales'?'لتر':data.currency});
        }
        return result;
    }
    const colors = ['#00d997','#19b5ff','#ff606b','#ffc418','#a98ae0','#4ebcb7'];
    const number = value => Number(value) || 0;
    const amount = value => window.PetroXWorkbench.decimalText(value);
    const clamp = percent => Math.max(0,Math.min(100,percent));
    function lineChart(el, item, data) {
        const points=item.points, values=points.map(p=>number(p.value));
        const high=Math.max(1,...values), low=Math.min(0,...values);
        const rawStep=(high-low)/4, power=10**Math.floor(Math.log10(rawStep));
        const step=[1,2,5,10].find(v=>v*power>=rawStep)*power;
        const min=Math.floor(low/step)*step, max=Math.ceil(high/step)*step;
        const width=Math.max(495,points.length*72+48), left=10, right=30, plot=svg('svg',{viewBox:'0 0 '+width+' 150', preserveAspectRatio:'none',role:'img','aria-label':item.title});
        const axis=svg('svg',{viewBox:'0 0 58 150',preserveAspectRatio:'none',class:'ds-axis','aria-hidden':'true'});
        const y=v=>117-(v-min)/(max-min)*87;
        function label(x,y,text,anchor='middle') {
            const node=svg('text',{x,y,'text-anchor':anchor}); node.textContent=text; plot.append(node);
        }
        for(let tick=min;tick<=max+step/10;tick+=step){
            plot.append(svg('line',{x1:left,y1:y(tick),x2:width-8,y2:y(tick),class:'ds-guide'}));
            const mark=svg('text',{x:55,y:y(tick)+4,'text-anchor':'end'});
            mark.textContent=Number(tick.toPrecision(6)).toLocaleString('en-US'); axis.append(mark);
        }
        const coords=values.map((v,i)=>[points.length===1?(width+left-right)/2:width-right-i/(points.length-1)*(width-left-right-12),y(v)]);
        const vertices=coords.map(pair=>pair.join(',')).join(' ');
        plot.append(svg('polygon',{points:vertices+' '+coords.at(-1)[0]+','+y(min)+' '+coords[0][0]+','+y(min),class:'ds-area'}));
        plot.append(svg('polyline',{points:vertices,class:'ds-line'}));
        coords.forEach(([x,cy],i)=>{
            const point=points[i], dot=svg('circle',{cx:x,cy,r:3.5,class:'ds-point','data-value':point.value});
            const tip=svg('title',{}); tip.textContent=point.label+' · '+amount(point.value); dot.append(tip); plot.append(dot);
            label(x,cy-9,amount(point.value)); label(x,138,String(point.label).replace(/^\d{4}-(\d{2})-(\d{2})$/,'$1/$2'));
        });
        plot.style.minWidth=Math.max(0,points.length*65+54)+'px';
        const frame=el('div',{class:'ds-scroll ds-line-scroll'},plot);
        const range=[data.periodStart,data.periodEnd].filter(Boolean).map(d=>String(d).replaceAll('-','/')).join(' - ');
        return el('div',{class:'ds-sales'},[el('small',{text:range,dir:'ltr'}),el('div',{class:'ds-plot'},[axis,frame])]);
    }
    function tankChart(el,item) {
        return el('div',{class:'ds-scroll ds-tanks'},item.points.map(p=>{
            const capacity=number(p.capacity), value=number(p.value), percent=capacity>0?value/capacity*100:null;
            const fill=el('i',{style:{height:clamp(percent)+'%',background:percent<30?'#ff606b':percent<50?'#ffc418':percent<85?'#19b5ff':'#00d997'}});
            return el('div',{class:'ds-tank'},[el('div',{class:'ds-tank-track'},fill),el('b',{dir:'ltr',text:percent==null?'—':amount(percent)+'%'}),el('small',{text:amount(p.value)+' / '+amount(p.capacity)+' '+(item.unit||'')}),el('small',{text:[p.label,p.detail].filter(Boolean).join(' · ')})]);
        }));
    }
    function list(el,item,key,data) {
        return el('div',{class:'ds-scroll ds-records'},item.points.map((p,i)=>{
            const parts=(p.detail || '').split(' • ');
            const time=key==='section:shifts' && data.operations?.[i]?.date;
            const val=time?new Date(time).toLocaleTimeString('en-GB',{hour:'2-digit',minute:'2-digit'}):p.value===''||p.value==null?'':amount(p.value);
            const record=el('div',{class:'ds-record'},[el('strong',{text:p.label}),el('b',{dir:'ltr',text:val}),el('small',{text:parts[0]}),el('small',{class:'ds-state',text:parts.slice(1).join(' • ')})]);
            if(key==='section:pumps') record.append(el('small',{class:'ds-reading',text:'القراءة الحالية'}));
            return record;
        }));
    }
    function donut(el,item) {
        const values=item.points.map(p=>Math.abs(number(p.value))), total=values.reduce((a,b)=>a+b,0);
        let end=0;
        const stops=values.map((v,i)=>{const start=end; end+=total?v/total*100:0; return colors[i%colors.length]+' '+start+'% '+end+'%';});
        const top=values.indexOf(Math.max(...values));
        const ring=el('div',{class:'ds-ring',style:{background:total?'conic-gradient('+stops.join(',')+')':'var(--ds-track)'}},el('div',{},[el('b',{dir:'ltr',text:amount(total?100*values[top]/total:0)+'%'}),el('small',{text:item.points[top].label})]));
        return el('div',{class:'ds-payment'},[ring,el('div',{class:'ds-scroll ds-legend'},item.points.map((p,i)=>el('div',{},[el('i',{style:{background:colors[i%colors.length]}}),el('span',{},[el('strong',{text:p.label}),el('small',{text:amount(p.value)+' '+(item.unit||'')})])])))]);
    }
    function bars(el,item) {
        const max=Math.max(1,...item.points.map(p=>Math.abs(number(p.value))));
        return el('div',{class:'ds-scroll ds-bars'},item.points.map(p=>el('div',{},[el('span',{text:p.label}),el('div',{},[el('small',{text:amount(p.value)+' '+(item.unit||'')}),el('i',{style:{width:clamp(Math.abs(number(p.value))/max*100)+'%'}})])])));
    }
    function render(el,data,top) {
        const cards=el('div',{class:'ds-metrics ds-scroll'}),panels=el('div',{class:'ds-panels ds-scroll'});
        for(const item of data.configuredItems ?? defaults(data)){
            const type=String(item.displayKind).toLowerCase(), key=item.builtinKey||'', index=key.startsWith('metric:')?Number(key.slice(7)):-1;
            const metric=metrics[index], glyph=item.iconKey || metric?.[0] || (type==='tanks'||key==='section:pumps'?'fuel':'chart');
            if(type==='card'){
                const card=el('article',{class:'ds-metric'},[el('span',{class:'ds-badge'},icon(glyph)),el('h2',{text:item.title}),el('strong',{dir:'ltr',text:amount(item.value)}),el('small',{text:item.unit||''}),el('small',{class:'ds-note',text:item.description||metric?.[2]||''})]);
                card.style.setProperty('--ds-accent',metric?.[1]||'#159fa2'); cards.append(card); continue;
            }
            const panel=el('article',{class:'ds-panel'},[el('h2',{},[icon(glyph),item.title])]);
            let body;
            if(!item.points?.length) body=el('p',{class:'ds-empty',text:'لا توجد بيانات متاحة للفترة المحددة.'});
            else if(type==='line') body=lineChart(el,item,data);
            else if(type==='tanks') body=tankChart(el,item);
            else if(type==='donut') body=donut(el,item);
            else if(type==='bars') body=bars(el,item);
            else body=list(el,item,key,data);
            if(item.description) panel.append(el('small',{class:'ds-description',text:item.description}));
            body.classList.add('ds-body'); panel.append(body); panels.append(panel);
        }
        const layout=el('div',{class:'ds-layout'},[top]);
        if(cards.childElementCount) layout.append(cards);
        if(panels.childElementCount) layout.append(panels);
        if(!cards.childElementCount && !panels.childElementCount) layout.append(el('p',{class:'ds-empty',text:'لم تُفعّل عناصر الإحصائية لهذا المستخدم.'}));
        return layout;
    }
    window.PetroXDashboard = {render,icon};
})();
