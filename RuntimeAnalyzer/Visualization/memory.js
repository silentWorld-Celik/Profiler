(() => {
  const host=document.querySelector('#chart-scroll'),svg=d3.select('#memory-chart'),empty=d3.select('#empty'),tip=d3.select('#tooltip');let roots=[];const pixelsPerMs=2.5;
  const flatten=(nodes,out=[])=>{nodes.forEach(n=>{out.push(n);flatten(n.children||[],out)});return out};
  function draw(){
    const all=flatten(roots),points=all.filter(d=>(!d.children||d.children.length===0)&&d.memoryAfter>0).sort((a,b)=>a.startMs-b.startMs),viewportWidth=Math.max(420,host.clientWidth),height=Math.max(280,host.clientHeight),margin={top:25,right:35,bottom:45,left:85};
    empty.style('display',points.length?'none':'block');svg.selectAll('*').remove();if(!points.length)return;
    const maxTime=Math.max(1,d3.max(points,d=>d.startMs+Math.max(d.durationMs,1))),width=Math.max(viewportWidth,margin.left+margin.right+maxTime*pixelsPerMs),minMemory=d3.min(points,d=>Math.min(d.memoryBefore,d.memoryAfter)),maxMemory=d3.max(points,d=>Math.max(d.memoryBefore,d.memoryAfter)),padding=Math.max(1024*1024,(maxMemory-minMemory)*.12);
    svg.attr('width',width).attr('height',height);const x=d3.scaleLinear().domain([0,maxTime]).range([margin.left,width-margin.right]),y=d3.scaleLinear().domain([Math.max(0,minMemory-padding),maxMemory+padding]).nice().range([height-margin.bottom,margin.top]);
    svg.append('g').attr('class','grid').attr('transform',`translate(${margin.left},0)`).call(d3.axisLeft(y).tickSize(-(width-margin.left-margin.right)).tickFormat(''));
    svg.append('g').attr('class','axis').attr('transform',`translate(0,${height-margin.bottom})`).call(d3.axisBottom(x).ticks(Math.max(6,Math.floor(width/160))).tickFormat(d=>`${d3.format('.0f')(d)} ms`));
    svg.append('g').attr('class','axis').attr('transform',`translate(${margin.left},0)`).call(d3.axisLeft(y).ticks(7).tickFormat(d=>`${d3.format('.2s')(d)}B`));
    svg.append('text').attr('fill','#bbb').attr('x',margin.left).attr('y',15).text('Target process private memory');
    const line=d3.line().x(d=>x(d.startMs+d.durationMs)).y(d=>y(d.memoryAfter)).curve(d3.curveMonotoneX),area=d3.area().x(d=>x(d.startMs+d.durationMs)).y0(height-margin.bottom).y1(d=>y(d.memoryAfter)).curve(d3.curveMonotoneX);
    svg.append('path').datum(points).attr('class','memory-area').attr('d',area);svg.append('path').datum(points).attr('class','memory-line').attr('d',line);
    svg.selectAll('circle.sample').data(points,d=>d.id).join('circle').attr('class','sample').attr('cx',d=>x(d.startMs+d.durationMs)).attr('cy',d=>y(d.memoryAfter)).attr('r',4).on('mousemove',(event,d)=>tip.style('display','block').style('left',`${event.pageX+12}px`).style('top',`${event.pageY+12}px`).text(`${d.name}\nTime: ${(d.startMs+d.durationMs).toFixed(2)} ms\nBefore: ${d.memoryBefore.toLocaleString()} bytes\nAfter: ${d.memoryAfter.toLocaleString()} bytes\nDelta: ${d.memoryDelta.toLocaleString()} bytes\nCLR allocated: ${d.allocatedBytes.toLocaleString()} bytes`)).on('mouseleave',()=>tip.style('display','none')).on('click',(event,d)=>window.chrome.webview.postMessage({type:'methodSelected',payload:{methodId:d.id}}));
  }
  window.chrome.webview.addEventListener('message',event=>{if(event.data?.type==='traceUpdate'){roots=event.data.payload||[];draw()}});window.addEventListener('resize',draw);
})();
