import fs from 'node:fs'
import path from 'node:path'

const root = process.cwd()
let changed = 0
let notFound = 0

const STAFF_TOKENS = /^--(bg|surface|surface-2|border|border-strong|text|text-muted|accent|accent-hover|accent-soft|accent-ring|success|success-soft|danger|danger-soft|warning|warning-soft|info|info-soft|shadow-sm|shadow):/

// Rule kinds
//   { line, to, when? }   replace one CSS line (matched on its trimmed text); `when` must match the nearest selector line above it
//   { remove, when? }     delete lines whose trimmed text matches the regex
//   { after, insert }     add lines after the first line matching the regex (skipped if the file already has them)
const files = {
    'src/assets/staff.css': [
        { remove: STAFF_TOKENS, when: /^\.staff \{$/ },   // tokens now live in src/style.css
        { line: 'background: #f7f5f2;', when: /^body:has\(\.staff\)/, to: 'background: var(--bg);' },
        { line: 'color: #9a948d;', to: 'color: var(--placeholder);' },
        { line: 'color: #fff;', when: /btn-primary/, to: 'color: var(--on-accent);' },
        { line: 'color: #fff;', when: /btn-success/, to: 'color: var(--on-success);' },
        { line: 'color: #fff;', when: /btn-danger(?!-outline)/, to: 'color: var(--on-danger);' },
        { line: 'background: #166534;', to: 'background: var(--success-strong);' },
        { line: 'border-color: #166534;', to: 'border-color: var(--success-strong);' },
        { line: 'background: #991b1b;', to: 'background: var(--danger-strong);' },
        { line: 'border-color: #991b1b;', to: 'border-color: var(--danger-strong);' },
        { line: 'border-color: #fed7aa;', to: 'border-color: var(--accent-border);' },
        { line: 'border-color: #bbf7d0;', to: 'border-color: var(--success-border);' },
        { line: 'border-color: #fecaca;', to: 'border-color: var(--danger-border);' },
        { line: 'border-color: #fde68a;', to: 'border-color: var(--warning-border);' },
        { line: 'border-color: #bfdbfe;', to: 'border-color: var(--info-border);' },
        { line: 'color: #991b1b;', to: 'color: var(--danger-text);' },
        { line: 'color: #166534;', to: 'color: var(--success-text);' },
        { line: 'color: #92400e;', to: 'color: var(--warning-text);' },
        { line: 'color: #1e40af;', to: 'color: var(--info-text);' },
    ],

    'src/views/MenuView.vue': [
        { after: /--m-warning-soft:/, unless: '--m-on-accent', insert: [
            '--m-on-accent: var(--on-accent, #fff);',
            '--m-danger-border: var(--danger-border, #fecaca);',
            '--m-danger-text: var(--danger-text, #991b1b);',
            '--m-success-border: var(--success-border, #bbf7d0);',
            '--m-success-text: var(--success-text, #166534);',
        ] },
        { line: 'color: #fff;', to: 'color: var(--m-on-accent);' },
        { line: 'background: rgba(255, 255, 255, 0.25);', to: 'background: color-mix(in srgb, var(--m-on-accent) 25%, transparent);' },
        { line: 'background: linear-gradient(90deg, #eee9e1 25%, #f6f2ec 37%, #eee9e1 63%);', to: 'background: linear-gradient(90deg, var(--m-surface-2) 25%, var(--m-border) 37%, var(--m-surface-2) 63%);' },
        { line: 'border-color: #fecaca;', to: 'border-color: var(--m-danger-border);' },
        { line: 'color: #991b1b;', to: 'color: var(--m-danger-text);' },
        { line: 'border: 1px solid #bbf7d0;', to: 'border: 1px solid var(--m-success-border);' },
        { line: 'color: #166534;', to: 'color: var(--m-success-text);' },
        { line: 'background: rgba(22, 101, 52, 0.12);', to: 'background: color-mix(in srgb, var(--m-success-text) 14%, transparent);' },
    ],

    'src/components/MenuItem.vue': [
        { line: 'color: #fff;', to: 'color: var(--on-accent, #fff);' },
    ],

    'src/views/TrackView.vue': [
        { line: 'color: #b00020;', to: 'color: var(--error-text);' },
        { line: 'border: 1px solid #ddd;', to: 'border: 1px solid var(--border);' },
        { line: 'border-left: 6px solid #9e9e9e;', to: 'border-left: 6px solid var(--st-neutral);' },
        { line: 'border-left-color: #e65100;', to: 'border-left-color: var(--st-received);' },
        { line: 'border-left-color: #1565c0;', to: 'border-left-color: var(--blue);' },
        { line: 'border-left-color: #2e7d32;', to: 'border-left-color: var(--st-done);' },
        { line: 'border-left-color: #9e9e9e;', to: 'border-left-color: var(--st-neutral);' },
        { line: 'border-left-color: #f9a825;', to: 'border-left-color: var(--st-pending);' },
        { line: 'color: #666;', to: 'color: var(--text-muted);' },
        { line: 'color: #888;', to: 'color: var(--text-muted);' },
        { line: 'color: #999;', to: 'color: var(--text-muted);' },
        { line: 'color: #444;', to: 'color: var(--page-text);' },
        { line: 'color: #222;', to: 'color: var(--page-text);' },
        { line: 'background: #fff8e1;', to: 'background: var(--notice-bg);' },
        { line: 'background: #e8f5e9;', to: 'background: var(--notice-ok-bg);' },
        { line: 'background: #1565c0;', to: 'background: var(--blue);' },
        { line: 'color: #fff;', to: 'color: var(--on-blue);' },
        { line: 'border-bottom: 4px solid #ddd;', to: 'border-bottom: 4px solid var(--border-strong);' },
        { line: 'border-bottom-color: #1565c0;', to: 'border-bottom-color: var(--blue);' },
        { line: 'color: #1b5e20;', to: 'color: var(--success-text);' },
    ],

    'src/views/LoginView.vue': [
        { line: 'border: 1px solid #bbb;', to: 'border: 1px solid var(--border-strong);' },
        { line: 'color: #fff;', to: 'color: var(--on-blue);' },
        { line: 'background: #1565c0;', to: 'background: var(--blue);' },
        { line: 'color: #b00020;', to: 'color: var(--error-text);' },
    ],

    'src/components/StaffNav.vue': [
        { line: 'border: 1px solid #bbb;', to: 'border: 1px solid var(--border-strong);' },
        { line: 'color: #222;', to: 'color: var(--page-text);' },
        { line: 'background: #1565c0;', to: 'background: var(--blue);' },
        { line: 'border-color: #1565c0;', to: 'border-color: var(--blue);' },
        { line: 'color: #fff;', to: 'color: var(--on-blue);' },
        { line: 'background: #fff;', to: 'background: var(--surface);' },
    ],

    'src/views/SalesView.vue': [
        { line: 'border: 1px solid #bbb;', to: 'border: 1px solid var(--border-strong);' },
        { line: 'background: #fff;', to: 'background: var(--surface);' },
        { line: 'border: 1px solid #e0e0e0;', to: 'border: 1px solid var(--border);' },
        { line: 'color: #666;', to: 'color: var(--text-muted);' },
        { line: 'color: #888;', to: 'color: var(--text-muted);' },
        { line: 'stroke: #ccc;', to: 'stroke: var(--border-strong);' },
        { line: 'fill: #777;', to: 'fill: var(--text-muted);' },
        { line: 'fill: #1565c0;', to: 'fill: var(--blue);' },
        { line: 'fill: #0d47a1;', to: 'fill: var(--blue-strong);' },
        { line: 'border-bottom: 1px solid #eee;', to: 'border-bottom: 1px solid var(--border);' },
        { line: 'color: #b00020;', to: 'color: var(--error-text);' },
        { line: 'background: #fff1f1;', to: 'background: var(--error-soft);' },
        { line: 'border: 1px solid #efcaca;', to: 'border: 1px solid var(--error-border);' },
    ],

    'src/views/AttentionView.vue': [
        { line: 'border-color: #bbf7d0;', to: 'border-color: var(--success-border);' },
        { line: 'color: #166534;', to: 'color: var(--success-text);' },
    ],

    'src/views/StaffView.vue': [
        { line: 'background: #efece6;', to: 'background: var(--column-bg);' },
    ],

    'src/components/OrderDetailPanel.vue': [
        { line: 'color: #999;', to: 'color: var(--text-muted);' },
        { line: 'background: #e8f5e9;', to: 'background: var(--success-soft);' },
        { line: 'color: #1b5e20;', to: 'color: var(--success-text);' },
    ],
}

function processFile(rel, rules) {
    const file = path.join(root, rel)
    if (!fs.existsSync(file)) {
        console.log(`MISSING  ${rel}`)
        notFound++
        return
    }

    const original = fs.readFileSync(file, 'utf8')
    const parts = original.split(/(\r?\n)/)   // [text, newline, text, newline, ...] keeps each line's own ending
    const hits = rules.map(() => 0)
    const out = []
    let selector = ''

    for (let p = 0; p < parts.length; p += 2) {
        let text = parts[p]
        const eol = parts[p + 1] ?? ''
        const trimmed = text.trim()
        const indent = text.slice(0, text.length - text.trimStart().length)

        if (/\{\s*$/.test(trimmed)) selector = trimmed

        let drop = false
        const extra = []

        rules.forEach((rule, i) => {
            if (drop) return
            if (rule.when && !rule.when.test(selector)) return

            if (rule.remove && rule.remove.test(trimmed)) {
                drop = true
                hits[i]++
            } else if (rule.line !== undefined && trimmed === rule.line) {
                text = indent + rule.to
                hits[i]++
            } else if (rule.after && rule.after.test(trimmed) && !original.includes(rule.unless)) {
                for (const add of rule.insert) extra.push(indent + add)
                hits[i]++
            }
        })

        if (drop) continue
        out.push(text, eol)
        for (const add of extra) out.push(add, eol || '\n')
    }

    const result = out.join('')
    const total = hits.reduce((a, b) => a + b, 0)
    if (result !== original) fs.writeFileSync(file, result)
    changed += total

    // a rule that found nothing is only worth mentioning if its result is not already in the file
    const alreadyDone = (rule) =>
        rule.remove ? true
        : rule.after ? original.includes(rule.unless)
        : original.includes(rule.to)
    const missing = rules.filter((rule, i) => hits[i] === 0 && !alreadyDone(rule))
    console.log(`${total ? 'EDITED ' : 'no-op  '} ${rel}  (${total} change${total === 1 ? '' : 's'})`)
    for (const rule of missing) {
        notFound++
        console.log(`     not found: ${rule.line ?? rule.remove ?? rule.after}`)
    }
}

for (const [rel, rules] of Object.entries(files)) processFile(rel, rules)

// index.html: apply the saved theme before the first paint, so there is no light flash
const htmlPath = path.join(root, 'index.html')
if (fs.existsSync(htmlPath)) {
    let html = fs.readFileSync(htmlPath, 'utf8')
    if (html.includes('ordahh.theme')) {
        console.log('no-op   index.html (already has the theme script)')
    } else {
        const snippet = [
            '    <meta name="color-scheme" content="light dark" />',
            '    <script>',
            '      (function () {',
            '        try {',
            "          var saved = localStorage.getItem('ordahh.theme');",
            "          var dark = saved === 'dark' || (saved !== 'light' && window.matchMedia('(prefers-color-scheme: dark)').matches);",
            "          document.documentElement.dataset.theme = dark ? 'dark' : 'light';",
            "        } catch (e) { document.documentElement.dataset.theme = 'light'; }",
            '      })();',
            '    </script>',
        ].join('\n')
        html = html.replace(/(\r?\n)?(\s*)<\/head>/, (m, nl, ws) => `\n${snippet}\n${ws}</head>`)
        fs.writeFileSync(htmlPath, html)
        changed++
        console.log('EDITED  index.html')
    }
} else {
    console.log('MISSING  index.html')
    notFound++
}

console.log(`\n${changed} change(s) made, ${notFound} item(s) not found.`)
if (notFound > 0) console.log('"not found" is normal if you already ran this, or if a file differs from the one I read. Paste me the list if unsure.')