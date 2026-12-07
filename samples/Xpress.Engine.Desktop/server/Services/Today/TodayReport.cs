using System.Globalization;
using System.Net;
using System.Text;

namespace Xpress.Engine.Server.Services;

/// <summary>
/// El día en un único fichero HTML, sin nada externo: totales arriba y cada dispositivo atendido
/// con sus ficheros (plegables). Se ve bien en claro y oscuro y se imprime limpio.
/// </summary>
public static class TodayReport
{
    // El servidor corre sin datos de idioma (globalización invariante): nombres y formatos a mano.
    private static readonly string[] Days = ["domingo", "lunes", "martes", "miércoles", "jueves", "viernes", "sábado"];
    private static readonly string[] Months = ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];
    private static readonly NumberFormatInfo Es = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = ".", NumberGroupSizes = [3] };

    public static string Html(DayView day, DateTime generated)
    {
        var date = DateOnly.ParseExact(day.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var title = $"{char.ToUpperInvariant(Days[(int)date.DayOfWeek][0])}{Days[(int)date.DayOfWeek][1..]}, {date.Day} de {Months[date.Month - 1]} de {date.Year}";
        var t = day.Totals;
        var copied = day.Devices.Where(d => d.Items.Any(f => !f.Deleted)).OrderBy(d => d.Start).ToList();
        var deleted = day.Devices.Where(d => d.Deleted > 0).OrderBy(d => d.Items.Where(f => f.Deleted).Min(f => f.At)).ToList();
        var h = new StringBuilder();
        h.Append($$"""
            <!DOCTYPE html>
            <html lang="es"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Xpress Copy · {{E(day.Date)}}</title>
            <style>{{Css}}</style></head>
            <body><div class="wrap">
            <header class="top">
              <div class="brand"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M13 2 4 14h7l-1 8 9-12h-7z"/></svg>Xpress Copy</div>
              <div class="when">Generado el {{generated.Day}} de {{Months[generated.Month - 1]}}, {{Clock(generated)}}</div>
            </header>
            <h1>{{E(title)}}</h1>
            <p class="lead">Lo copiado y lo borrado en cada dispositivo.</p>
            <nav class="tabs" role="tablist">
              <button role="tab" data-tab="copied" aria-selected="true">Copiado <b>{{t.Files.ToString("N0", Es)}}</b></button>
              <button role="tab" data-tab="deleted" aria-selected="false">Borrados <b class="{{(t.Deleted > 0 ? "bad" : "")}}">{{t.Deleted.ToString("N0", Es)}}</b></button>
            </nav>
            <section class="panel" id="copied">
            <h2 class="ptitle">Copiado</h2>
            <div class="kpis">
              <div class="kpi main"><span>Copiado</span><b>{{E(Size(t.Bytes))}}</b></div>
              <div class="kpi"><span>Dispositivos</span><b>{{copied.Count}}</b></div>
              <div class="kpi"><span>Ficheros</span><b>{{t.Files.ToString("N0", Es)}}</b></div>
              <div class="kpi{{(t.Errors > 0 ? " bad" : "")}}"><span>Con error</span><b>{{t.Errors}}</b></div>
            </div>
            """);

        h.Append("<p class=\"legend\"><span><i class=\"who ok\"></i>Copiado fuera de la app</span></p>");
        if (copied.Count == 0) h.Append("<p class=\"empty\">Este día no se copió nada.</p>");
        else
        {
            h.Append("<div class=\"devices\">");
            foreach (var d in copied)
            {
                var copiedOutside = d.Items.Count(f => !f.Deleted && !f.Failed && f.Reason is not null);
                h.Append($$"""
                    <details class="dev">
                      <summary>
                        <span class="time">{{Time(d.Start)}}<i>→</i>{{Time(d.End)}}</span>
                        <span class="name"><b>{{E(d.Name)}}</b><small>{{E(Kind(d.Kind))}}</small></span>
                        <span class="num">{{d.Files.ToString("N0", Es)}} <small>ficheros</small></span>
                        <span class="num">{{E(Size(d.Bytes))}}</span>
                        <span class="num mute">{{(d.Speed > 0 ? E(Size((long)d.Speed)) + "/s" : "—")}}</span>
                        <span class="tags">{{(copiedOutside > 0 ? $"<span class=\"tag del\" title=\"{copiedOutside} copiados fuera de la app\"><i class=\"who ok\"></i>{copiedOutside}</span>" : "")}}{{(d.Errors > 0 ? $"<span class=\"tag\">{d.Errors} con error</span>" : "")}}</span>
                      </summary>
                      <table><tbody>
                    """);
                foreach (var f in d.Items.Where(f => !f.Deleted))
                {
                    var cls = f.Failed ? " class=\"bad\"" : f.Repeat ? " class=\"rep\"" : "";
                    var note = f.Failed ? $"<em>Error{(f.Reason is { Length: > 0 } r ? ": " + E(r) : "")}</em>" : f.Repeat ? "<em>Repetido</em>" : "";
                    var dot = !f.Failed && f.Reason is not null ? "<i class=\"who ok\" title=\"Fuera de la app\"></i>" : "";
                    h.Append($"<tr{cls}><td class=\"time\">{Time(f.At)}</td><td class=\"file\"><b>{dot}{E(Path.GetFileName(f.Path))}</b><small>{E(Folder(f.Path))}</small>{note}</td><td class=\"num\">{E(Size(f.Size))}</td></tr>");
                }
                h.Append("</tbody></table></details>");
            }
            h.Append("</div>");
        }

        // Lo borrado de cada dispositivo, en su pestaña: cada fichero con su carpeta y quién lo borró.
        h.Append($$"""
            </section>
            <section class="panel" id="deleted" hidden>
            <h2 class="ptitle">Borrados</h2>
            <div class="kpis">
              <div class="kpi main del"><span>Borrado</span><b>{{E(Size(t.DeletedBytes))}}</b></div>
              <div class="kpi"><span>Dispositivos</span><b>{{deleted.Count}}</b></div>
              <div class="kpi"><span>Ficheros</span><b>{{t.Deleted.ToString("N0", Es)}}</b></div>
              <div class="kpi"><span>Fuera de la app</span><b>{{deleted.Sum(d => d.Items.Count(f => f.Deleted && f.Reason is not null))}}</b></div>
            </div>
            """);
        h.Append("<p class=\"legend\"><span><i class=\"who\"></i>Borrado fuera de la app</span></p>");
        if (deleted.Count == 0) h.Append("<p class=\"empty\">Este día no se borró nada.</p>");
        else
        {
            h.Append("<div class=\"devices\">");
            foreach (var d in deleted)
            {
                var gone = d.Items.Where(f => f.Deleted).ToList();
                var outside = gone.Count(f => f.Reason is not null);
                h.Append($$"""
                    <details class="dev">
                      <summary>
                        <span class="time">{{Time(gone[0].At)}}<i>→</i>{{Time(gone[^1].At)}}</span>
                        <span class="name"><b>{{E(d.Name)}}</b><small>{{E(Kind(d.Kind))}}</small></span>
                        <span class="num">{{gone.Count.ToString("N0", Es)}} <small>ficheros</small></span>
                        <span class="num">{{E(Size(gone.Sum(f => f.Size)))}}</span>
                        <span></span>
                        <span class="tags">{{(outside > 0 ? $"<span class=\"tag\" title=\"{outside} borrados fuera de la app\"><i class=\"who\"></i>{outside}</span>" : "")}}</span>
                      </summary>
                      <table><tbody>
                    """);
                foreach (var f in gone)
                    h.Append($"<tr class=\"gone\"><td class=\"time\">{Time(f.At)}</td><td class=\"file\"><b>{(f.Reason is not null ? "<i class=\"who\" title=\"Fuera de la app\"></i>" : "")}{E(Path.GetFileName(f.Path))}</b><small>{E(Folder(f.Path))}</small></td><td class=\"num\">{E(Size(f.Size))}</td></tr>");
                h.Append("</tbody></table></details>");
            }
            h.Append("</div>");
        }
        h.Append("</section>");

        h.Append("""
            <footer>Xpress Copy</footer>
            </div>
            <script>
            // Pestañas: una a la vista. Al imprimir, las dos y todo desplegado.
            const tabs = document.querySelectorAll('[data-tab]');
            tabs.forEach(b => b.addEventListener('click', () => {
              tabs.forEach(o => o.setAttribute('aria-selected', String(o === b)));
              document.querySelectorAll('.panel').forEach(p => p.hidden = p.id !== b.dataset.tab);
            }));
            addEventListener('beforeprint', () => {
              document.querySelectorAll('details').forEach(d => d.open = true);
              document.querySelectorAll('.panel').forEach(p => p.hidden = false);
            });
            </script>
            </body></html>
            """);
        return h.ToString();
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
    private static string Time(DateTime utc) => Clock(utc.ToLocalTime());
    private static string Clock(DateTime local) => local.ToString("h:mm tt", CultureInfo.InvariantCulture);
    private static string Folder(string path) => Path.GetDirectoryName(path) is { Length: > 0 } d ? d.Replace('\\', '/') : "";

    private static string Kind(string kind) => kind switch
    {
        "boot" => "Disco del sistema",
        "hdd" => "Disco interno",
        "external" => "Disco externo",
        "network" => "Red",
        "memory" => "Memoria",
        "cell" => "Celular",
        _ => "",
    };

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => (bytes / (double)(1L << 40)).ToString("0.##", Es) + " TB",
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.#", Es) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.#", Es) + " MB",
        >= 1L << 10 => (bytes / 1024.0).ToString("0", Es) + " KB",
        _ => bytes + " B",
    };

    private const string Css = """
        :root{--bg:#f6f5f2;--card:#fff;--ink:#16171a;--mute:#6b6e76;--line:#e5e3de;--acc:#e8590c;--bad:#c92a2a;--ok:#2b8a3e;--soft:#f0eee9}
        @media (prefers-color-scheme:dark){:root{--bg:#111214;--card:#1a1b1f;--ink:#ecebe8;--mute:#8d9099;--line:#2a2c31;--acc:#ff8a3d;--bad:#ff6b6b;--ok:#51cf66;--soft:#202126}}
        *{box-sizing:border-box}
        body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.45 -apple-system,BlinkMacSystemFont,"Segoe UI",Inter,Roboto,sans-serif;-webkit-font-smoothing:antialiased}
        .wrap{max-width:980px;margin:0 auto;padding:40px 28px 56px}
        .top{display:flex;justify-content:space-between;align-items:center;color:var(--mute);font-size:12.5px}
        .brand{display:flex;gap:8px;align-items:center;font-weight:650;color:var(--ink);letter-spacing:.2px;font-size:14px}
        .brand svg{width:20px;height:20px;fill:var(--acc)}
        h1{font-size:34px;line-height:1.15;letter-spacing:-.6px;margin:36px 0 6px;font-weight:700}
        .lead{color:var(--mute);margin:0 0 28px}
        h2{font-size:12px;text-transform:uppercase;letter-spacing:1.2px;color:var(--mute);margin:40px 0 12px;font-weight:600}
        .kpis{display:grid;grid-template-columns:1.6fr 1fr 1fr 1fr;gap:1px;background:var(--line);border:1px solid var(--line);border-radius:14px;overflow:hidden}
        .kpi{background:var(--card);padding:18px 20px;display:flex;flex-direction:column;gap:4px}
        .kpi span{color:var(--mute);font-size:12.5px}
        .kpi b{font-size:26px;font-weight:650;letter-spacing:-.4px;font-variant-numeric:tabular-nums}
        .kpi.main b{font-size:34px;color:var(--acc)}
        .kpi.bad b{color:var(--bad)}
        .kpi.main.del b{color:var(--bad)}
        .tabs{display:flex;gap:4px;border-bottom:1px solid var(--line);margin:8px 0 24px}
        .tabs button{font:inherit;font-size:15px;font-weight:600;color:var(--mute);background:none;border:0;border-bottom:2px solid transparent;margin-bottom:-1px;padding:10px 14px;cursor:pointer;display:flex;gap:8px;align-items:center}
        .tabs button b{font-weight:600;font-size:12px;background:var(--soft);border:1px solid var(--line);border-radius:99px;padding:1px 8px;font-variant-numeric:tabular-nums}
        .tabs button b.bad{color:var(--bad);border-color:currentColor;background:none}
        .tabs button:hover{color:var(--ink)}
        .tabs button[aria-selected=true]{color:var(--acc);border-bottom-color:var(--acc)}
        .ptitle{display:none}
        tr.gone td.file b,tr.gone td.num{color:var(--bad)}
        .who{display:inline-block;width:7px;height:7px;border-radius:50%;margin-right:8px;vertical-align:2px;background:var(--bad)}
        .who.ok{background:var(--ok)}

        .legend{color:var(--mute);font-size:12.5px;margin:14px 2px 0;display:flex;gap:18px}
        .panel .devices{margin-top:24px}
        .kpi small{color:var(--mute);font-size:12px}
        .devices{display:flex;flex-direction:column;border:1px solid var(--line);border-radius:14px;overflow:hidden;background:var(--card)}
        .dev+.dev{border-top:1px solid var(--line)}
        summary{list-style:none;cursor:pointer;display:grid;grid-template-columns:178px minmax(0,1fr) 110px 90px 90px 200px;align-items:center;gap:12px;padding:14px 20px}
        summary::-webkit-details-marker{display:none}
        summary:hover{background:var(--soft)}
        .dev[open] summary{background:var(--soft);border-bottom:1px solid var(--line)}
        .time{color:var(--mute);font-variant-numeric:tabular-nums;white-space:nowrap}
        .time i{font-style:normal;margin:0 5px;opacity:.6}
        .name{display:flex;flex-direction:column;min-width:0}
        .name b{font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .name small,.num small{color:var(--mute);font-size:12px}
        .num{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}
        .mute{color:var(--mute)}
        .tags{justify-self:end;display:flex;flex-wrap:wrap;justify-content:flex-end;gap:4px 6px;min-width:0}
        .tag.del{color:var(--mute)}
        .tag{color:var(--bad);font-size:12px;font-weight:600;border:1px solid currentColor;border-radius:99px;padding:1px 9px;white-space:nowrap}
        table{width:100%;border-collapse:collapse}
        td{padding:8px 20px;border-top:1px solid var(--line);vertical-align:top}
        tr:first-child td{border-top:0}
        td.time{width:198px}
        td.file{min-width:0;word-break:break-word}
        td.file b{font-weight:500;display:block}
        td.file small{color:var(--mute);font-size:12px}
        td.file em{display:block;font-style:normal;font-size:12px;color:var(--mute)}
        tr.bad td.file em,tr.bad td.file b{color:var(--bad)}
        tr.rep td{opacity:.65}
        tr.del td.file b{text-decoration:line-through;text-decoration-color:var(--mute)}
        tr.sub td{background:var(--soft);font-size:12px;font-weight:600;text-transform:uppercase;letter-spacing:.8px;color:var(--mute);padding-top:10px;padding-bottom:10px}
        td.num{width:100px}
        .empty{padding:40px;text-align:center;color:var(--mute);background:var(--card);border:1px solid var(--line);border-radius:14px}
        footer{margin-top:40px;color:var(--mute);font-size:12px;text-align:center}
        @media (max-width:720px){.kpis{grid-template-columns:1fr 1fr}summary{grid-template-columns:1fr auto;}summary .time,summary .mute{display:none}}
        @media print{.tabs{display:none}.ptitle{display:block}.panel[hidden]{display:block}:root{--bg:#fff;--card:#fff;--ink:#000;--mute:#555;--line:#ddd;--soft:#f6f6f6}.wrap{padding:0}summary:hover{background:none}.dev{break-inside:avoid-page}}
        """;
}
