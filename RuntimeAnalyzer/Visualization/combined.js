(() => {
  const host = document.querySelector('#chart-scroll');
  const svg = d3.select('#combined-chart');
  const empty = d3.select('#empty');
  const tip = d3.select('#tooltip');

  let roots = [];
  const pixelsPerMs = 2.8;

  const flatten = (nodes, out = []) => {
    nodes.forEach(n => {
      out.push(n);
      flatten(n.children || [], out);
    });
    return out;
  };

  function formatBytes(bytes, signed = false) {
    if (bytes === undefined || bytes === null) return '0 B';
    const sign = signed ? (bytes > 0 ? '+' : (bytes < 0 ? '-' : '±')) : (bytes < 0 ? '-' : '');
    const abs = Math.abs(bytes);
    if (abs >= 1024 * 1024 * 1024) return `${sign}${(abs / (1024 * 1024 * 1024)).toFixed(2)} GB`;
    if (abs >= 1024 * 1024) return `${sign}${(abs / (1024 * 1024)).toFixed(1)} MB`;
    if (abs >= 1024) return `${sign}${(abs / 1024).toFixed(0)} KB`;
    return `${sign}${abs} B`;
  }

  function draw() {
    const nodes = flatten(roots);
    empty.style('display', nodes.length ? 'none' : 'block');
    svg.selectAll('*').remove();
    if (!nodes.length) return;

    const viewportWidth = Math.max(480, host.clientWidth);
    const height = Math.max(340, host.clientHeight);
    const margin = { top: 40, right: 90, bottom: 42, left: 65 };

    const threads = [...new Set(nodes.map(n => n.threadId))].sort((a, b) => a - b);
    const threadIndex = new Map(threads.map((t, i) => [t, i]));

    const maxTime = Math.max(1, d3.max(nodes, d => d.startMs + Math.max(d.durationMs, 0.5)));
    const width = Math.max(viewportWidth, margin.left + margin.right + maxTime * pixelsPerMs);

    svg.attr('width', width).attr('height', height);

    // Defs for gradients
    const defs = svg.append('defs');
    const gradPos = defs.append('linearGradient').attr('id', 'memory-gradient-pos').attr('x1', '0%').attr('y1', '0%').attr('x2', '0%').attr('y2', '100%');
    gradPos.append('stop').attr('offset', '0%').attr('stop-color', '#00e5ff').attr('stop-opacity', 0.5);
    gradPos.append('stop').attr('offset', '100%').attr('stop-color', '#00e5ff').attr('stop-opacity', 0.0);

    // Scales
    const x = d3.scaleLinear().domain([0, maxTime]).range([margin.left, width - margin.right]);

    // Memory points (filter points with valid memory data, sorted by timestamp)
    const memPoints = nodes.filter(d => d.memoryAfter > 0 || d.memoryDelta !== 0).sort((a, b) => (a.startMs + a.durationMs) - (b.startMs + b.durationMs));

    let minDelta = 0;
    let maxDelta = 0;
    if (memPoints.length > 0) {
      minDelta = d3.min(memPoints, d => d.memoryDelta) || 0;
      maxDelta = d3.max(memPoints, d => d.memoryDelta) || 0;
    }
    if (minDelta > 0) minDelta = 0;
    if (maxDelta < 0) maxDelta = 0;
    const deltaRange = Math.max(1024 * 64, maxDelta - minDelta);
    const padding = deltaRange * 0.18;

    const yMemory = d3.scaleLinear()
      .domain([minDelta - padding, maxDelta + padding])
      .range([height - margin.bottom, margin.top]);

    // Colors
    const flameColor = d3.scaleOrdinal(d3.schemeTableau10);

    // Lane and depth metrics for Bottom-Up Flame Graph
    const laneHeight = Math.max(50, (height - margin.top - margin.bottom) / Math.max(1, threads.length));
    const maxDepth = Math.max(1, d3.max(nodes, d => d.depth) || 1);
    const barHeight = Math.max(16, Math.min(24, (laneHeight - 12) / (maxDepth + 1)));

    // Grid lines for memory
    svg.append('g')
      .attr('class', 'grid')
      .attr('transform', `translate(${margin.left},0)`)
      .call(d3.axisLeft(yMemory).ticks(6).tickSize(-(width - margin.left - margin.right)).tickFormat(''));

    // Zero delta reference line
    const zeroY = yMemory(0);
    if (zeroY >= margin.top && zeroY <= height - margin.bottom) {
      svg.append('line')
        .attr('class', 'zero-line')
        .attr('x1', margin.left)
        .attr('x2', width - margin.right)
        .attr('y1', zeroY)
        .attr('y2', zeroY);

      svg.append('text')
        .attr('class', 'zero-label')
        .attr('x', width - margin.right + 6)
        .attr('y', zeroY + 3)
        .text('0 B');
    }

    // Thread lane indicators & backgrounds
    threads.forEach(t => {
      const tIdx = threadIndex.get(t);
      const laneTop = margin.top + tIdx * laneHeight;
      const laneBottom = laneTop + laneHeight;

      svg.append('text')
        .attr('class', 'lane-label')
        .attr('x', 8)
        .attr('y', laneBottom - 8)
        .text(`Thread ${t}`);
    });

    // Chart container
    const chartG = svg.append('g').attr('class', 'chart-viewport');

    // Bottom-Up Flame Chart Bars
    // Bottom baseline for thread t = margin.top + (tIdx + 1) * laneHeight - 6
    const flameG = chartG.append('g').attr('class', 'flame-layer');
    const flameNodes = flameG.selectAll('g.call')
      .data(nodes, d => d.id)
      .join(enter => {
        const g = enter.append('g').attr('class', 'call');
        g.append('rect').attr('class', 'node');
        g.append('text').attr('class', 'label');
        return g;
      });

    function getFlameY(d) {
      const tIdx = threadIndex.get(d.threadId) || 0;
      const laneBottom = margin.top + (tIdx + 1) * laneHeight - 6;
      return laneBottom - (d.depth + 1) * barHeight;
    }

    flameNodes.attr('transform', d => `translate(${x(d.startMs)},${getFlameY(d)})`);

    flameNodes.select('rect')
      .attr('width', d => Math.max(2, x(d.startMs + Math.max(d.durationMs, 0.4)) - x(d.startMs)))
      .attr('height', barHeight - 2)
      .attr('fill', d => flameColor(d.name))
      .on('mousemove', (event, d) => {
        tip.style('display', 'block')
          .style('left', `${event.pageX + 14}px`)
          .style('top', `${event.pageY + 14}px`)
          .text(`${d.name}\nDuration: ${d.durationMs.toFixed(2)} ms (Self: ${d.selfDurationMs.toFixed(2)} ms)\nThread: ${d.threadId} | Depth: ${d.depth}\nMemory Before: ${d.memoryBefore.toLocaleString()} B\nMemory After: ${d.memoryAfter.toLocaleString()} B\nMemory Delta: ${formatBytes(d.memoryDelta, true)}\nCLR Allocated: ${d.allocatedBytes.toLocaleString()} B${d.fileName ? `\nLocation: ${d.fileName}${d.lineNumber ? `:${d.lineNumber}` : ''}` : ''}`);
      })
      .on('mouseleave', () => tip.style('display', 'none'))
      .on('click', (event, d) => {
        if (window.chrome?.webview) {
          window.chrome.webview.postMessage({ type: 'methodSelected', payload: { methodId: d.id } });
        }
      });

    flameNodes.select('text')
      .attr('x', 4)
      .attr('y', (barHeight - 2) / 2 + 4)
      .text(d => `${d.name} (${d.durationMs.toFixed(1)}ms)`)
      .each(function(d) {
        const available = Math.max(0, x(d.startMs + Math.max(d.durationMs, 0.4)) - x(d.startMs) - 8);
        if (this.getComputedTextLength() > available) {
          d3.select(this).text(available > 25 ? `${d.name.split('.').pop()}…` : '');
        }
      });

    // Memory Line Chart (Overlaid on top of flame chart)
    const memG = chartG.append('g').attr('class', 'memory-layer');

    const lineGen = d3.line()
      .x(d => x(d.startMs + d.durationMs))
      .y(d => yMemory(d.memoryDelta))
      .curve(d3.curveMonotoneX);

    const areaGen = d3.area()
      .x(d => x(d.startMs + d.durationMs))
      .y0(yMemory(0))
      .y1(d => yMemory(d.memoryDelta))
      .curve(d3.curveMonotoneX);

    if (memPoints.length > 0) {
      memG.append('path')
        .datum(memPoints)
        .attr('class', 'memory-area-pos')
        .attr('d', areaGen);

      memG.append('path')
        .datum(memPoints)
        .attr('class', 'memory-line')
        .attr('d', lineGen);

      // Memory Sample Markers
      const dots = memG.selectAll('circle.sample-dot')
        .data(memPoints, d => d.id)
        .join('circle')
        .attr('class', 'sample-dot')
        .attr('cx', d => x(d.startMs + d.durationMs))
        .attr('cy', d => yMemory(d.memoryDelta))
        .attr('r', 4.5)
        .on('mousemove', (event, d) => {
          tip.style('display', 'block')
            .style('left', `${event.pageX + 14}px`)
            .style('top', `${event.pageY + 14}px`)
            .text(`Memory Sample: ${d.name}\nTime: ${(d.startMs + d.durationMs).toFixed(2)} ms\nMemory Delta: ${formatBytes(d.memoryDelta, true)}\nMemory Before: ${d.memoryBefore.toLocaleString()} B\nMemory After: ${d.memoryAfter.toLocaleString()} B\nAllocated: ${d.allocatedBytes.toLocaleString()} B`);
        })
        .on('mouseleave', () => tip.style('display', 'none'))
        .on('click', (event, d) => {
          if (window.chrome?.webview) {
            window.chrome.webview.postMessage({ type: 'methodSelected', payload: { methodId: d.id } });
          }
        });
    }

    // Axes
    const xAxisGroup = svg.append('g')
      .attr('class', 'axis x-axis')
      .attr('transform', `translate(0,${height - margin.bottom})`)
      .call(d3.axisBottom(x).ticks(Math.max(6, Math.floor(width / 150))).tickFormat(d => `${Math.round(d)} ms`));

    const yMemAxisGroup = svg.append('g')
      .attr('class', 'axis memory-axis')
      .attr('transform', `translate(${width - margin.right},0)`)
      .call(d3.axisRight(yMemory).ticks(7).tickFormat(d => formatBytes(d, true)));

    // Zoom and Pan interaction
    const zoom = d3.zoom()
      .scaleExtent([1, 20])
      .translateExtent([[margin.left, 0], [width - margin.right, height]])
      .on('zoom', event => {
        const zx = event.transform.rescaleX(x);

        // Update Flame bars
        flameNodes.attr('transform', d => `translate(${zx(d.startMs)},${getFlameY(d)})`);
        flameNodes.select('rect')
          .attr('width', d => Math.max(2, zx(d.startMs + Math.max(d.durationMs, 0.4)) - zx(d.startMs)));

        flameNodes.select('text').each(function(d) {
          const available = Math.max(0, zx(d.startMs + Math.max(d.durationMs, 0.4)) - zx(d.startMs) - 8);
          d3.select(this).text(available > 25 ? `${d.name} (${d.durationMs.toFixed(1)}ms)` : '');
        });

        // Update Memory Line & Area
        if (memPoints.length > 0) {
          const zoomLine = d3.line()
            .x(d => zx(d.startMs + d.durationMs))
            .y(d => yMemory(d.memoryDelta))
            .curve(d3.curveMonotoneX);

          const zoomArea = d3.area()
            .x(d => zx(d.startMs + d.durationMs))
            .y0(yMemory(0))
            .y1(d => yMemory(d.memoryDelta))
            .curve(d3.curveMonotoneX);

          memG.select('.memory-line').attr('d', zoomLine(memPoints));
          memG.select('.memory-area-pos').attr('d', zoomArea(memPoints));

          memG.selectAll('circle.sample-dot')
            .attr('cx', d => zx(d.startMs + d.durationMs));
        }

        // Update X Axis
        xAxisGroup.call(d3.axisBottom(zx).ticks(Math.max(6, Math.floor(width / 150))).tickFormat(d => `${Math.round(d)} ms`));
      });

    svg.call(zoom);

    // Auto-scroll to latest updates
    requestAnimationFrame(() => {
      host.scrollLeft = host.scrollWidth - host.clientWidth;
    });
  }

  window.chrome?.webview?.addEventListener('message', event => {
    if (event.data?.type === 'traceUpdate') {
      roots = event.data.payload || [];
      draw();
    }
  });

  window.addEventListener('resize', draw);
})();
