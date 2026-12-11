
<script setup>
import { ref, computed, watch, onMounted } from 'vue'
import { useApi } from '../composables/useApi'
import StaffNav from '../components/StaffNav.vue'

const { authFetch } = useApi()

const days = ref(7)
const report = ref(null)
const loading = ref(true)
const error = ref('')

let requestId = 0

async function load() {
        const mine = ++requestId
        loading.value = true

        try {
            const response = await authFetch(`/api/admin/reports/sales?days=${days.value}`)
            if (!response.ok) throw new Error(`Server returned ${response.status}`)

            const data = await response.json()
            if (mine !== requestId) return

            report.value = data
            error.value = ''
        } catch (e) {
            if (mine !== requestId) return

            if (e.message !== 'Session expired') {
                error.value = 'Could not load the report.'
            }
            console.error(e)
        } finally {
            if (mine === requestId) loading.value = false
        }
}

onMounted(load)
watch(days, load)

const averageOrder = computed(() =>
        report.value && report.value.orders > 0
            ? report.value.revenue / report.value.orders
            : 0
)

// Chart
const W = 640
const H = 240
const PAD = { left: 65, right: 12, top: 18, bottom: 32 }

const maxRevenue = computed(() =>
        Math.max(1, ...(report.value?.daily.map(d => d.revenue) ?? [0]))
)

const bars = computed(() => {
        const daily = report.value?.daily ?? []
        const slot = (W - PAD.left - PAD.right) / Math.max(daily.length, 1)
        const barWidth = slot * 0.7
        const plotHeight = H - PAD.top - PAD.bottom

        return daily.map((d, i) => {
            const height = (d.revenue / maxRevenue.value) * plotHeight

            return {
                ...d,
                x: PAD.left + i * slot + (slot - barWidth) / 2,
                y: H - PAD.bottom - height,
                width: barWidth,
                height,
                labelX: PAD.left + i * slot + slot / 2,
            }
        })
})

const labelStep = computed(() =>
        Math.ceil((report.value?.daily.length ?? 1) / 8)
)

function shortDate(iso) {
        return new Date(`${iso}T00:00:00Z`).toLocaleDateString('en', {
            month: 'short',
            day: 'numeric',
            timeZone: 'UTC',
        })
}

function money(value) {
        return `$${Number(value).toFixed(2)}`
}
</script>

<template>
    <main class="staff">
        <StaffNav />

        <header class="page-head">
            <div>
                <h1>Sales</h1>
                <p class="muted">Revenue and completed order performance.</p>
            </div>

            <label class="period-field">
                Period
                <select v-model.number="days">
                    <option :value="1">Today</option>
                    <option :value="7">Last 7 days</option>
                    <option :value="14">Last 14 days</option>
                    <option :value="30">Last 30 days</option>
                    <option :value="90">Last 90 days</option>
                </select>
            </label>
        </header>

        <p v-if="loading && report" class="muted updating">
            Updating report...
        </p>

        <p v-if="loading && !report" class="loading">
            Loading sales report...
        </p>

        <p v-else-if="error" class="alert alert-error">
            {{ error }}
        </p>

        <template v-else-if="report">
            <section class="summary-grid">
                <article class="card summary-card">
                    <span class="card-label">Revenue</span>
                    <strong>{{ money(report.revenue) }}</strong>
                    <span class="card-description">Completed orders</span>
                </article>

                <article class="card summary-card">
                    <span class="card-label">Orders</span>
                    <strong>{{ report.orders }}</strong>
                    <span class="card-description">Completed orders</span>
                </article>

                <article class="card summary-card">
                    <span class="card-label">Average order</span>
                    <strong>{{ money(averageOrder) }}</strong>
                    <span class="card-description">Revenue per order</span>
                </article>
            </section>

            <p class="muted report-note">
                Only completed orders are counted, on the day they were completed.
                Days are UTC days.
            </p>

            <section class="card report-section">
                <div class="section-heading">
                    <div>
                        <h2>Revenue per day</h2>
                        <p class="muted">Daily revenue across the selected period.</p>
                    </div>
                </div>

                <p v-if="report.orders === 0" class="empty">
                    No completed orders in this period.
                </p>

                <div v-else class="chart-wrap">
                    <svg :viewBox="`0 0 ${W} ${H}`"
                         class="chart"
                         role="img"
                         aria-label="Revenue per day">
                        <line :x1="PAD.left"
                              :y1="H - PAD.bottom"
                              :x2="W - PAD.right"
                              :y2="H - PAD.bottom"
                              class="axis" />

                        <line :x1="PAD.left"
                              :y1="PAD.top"
                              :x2="PAD.left"
                              :y2="H - PAD.bottom"
                              class="axis" />

                        <text :x="PAD.left - 8"
                              :y="PAD.top + 8"
                              text-anchor="end"
                              class="tick">
                            {{ money(maxRevenue) }}
                        </text>

                        <text :x="PAD.left - 8"
                              :y="H - PAD.bottom"
                              text-anchor="end"
                              class="tick">
                            $0
                        </text>

                        <g v-for="(bar, i) in bars" :key="bar.date">
                            <rect :x="bar.x"
                                  :y="bar.y"
                                  :width="bar.width"
                                  :height="bar.height"
                                  class="bar">
                                <title>
                                    {{ shortDate(bar.date) }}:
                                    {{ money(bar.revenue) }}
                                    from {{ bar.orders }} orders
                                </title>
                            </rect>

                            <text v-if="i % labelStep === 0"
                                  :x="bar.labelX"
                                  :y="H - PAD.bottom + 19"
                                  text-anchor="middle"
                                  class="tick">
                                {{ shortDate(bar.date) }}
                            </text>
                        </g>
                    </svg>
                </div>
            </section>

            <section class="card report-section">
                <div class="section-heading">
                    <div>
                        <h2>Top items</h2>
                        <p class="muted">Best-selling items in this period.</p>
                    </div>
                </div>

                <p v-if="report.topItems.length === 0" class="empty">
                    Nothing sold in this period.
                </p>

                <div v-else class="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Item</th>
                                <th class="num">Sold</th>
                                <th class="num">Revenue</th>
                            </tr>
                        </thead>

                        <tbody>
                            <tr v-for="item in report.topItems" :key="item.name">
                                <td><strong>{{ item.name }}</strong></td>
                                <td class="num">{{ item.quantity }}</td>
                                <td class="num">{{ money(item.revenue) }}</td>
                            </tr>
                        </tbody>
                    </table>
                </div>
            </section>
        </template>
    </main>
</template>

<style scoped>
    .staff {
        max-width: 1100px;
        margin: 0 auto;
        padding: 1rem;
    }

    .page-head {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 1rem;
        margin-bottom: 1.25rem;
    }

    h1 {
        margin: 0;
    }

    .page-head p {
        margin: 0.35rem 0 0;
    }

    .period-field {
        display: grid;
        gap: 0.35rem;
        font-weight: 600;
        font-size: 0.9rem;
    }

        .period-field select {
            min-width: 150px;
            padding: 0.55rem 0.75rem;
            border: 1px solid var(--border-strong);
            border-radius: 8px;
            background: var(--surface);
            font: inherit;
        }

    .summary-grid {
        display: grid;
        grid-template-columns: repeat(3, minmax(0, 1fr));
        gap: 1rem;
    }

    .card {
        padding: 1.1rem;
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 10px;
    }

    .summary-card {
        display: flex;
        flex-direction: column;
        gap: 0.4rem;
    }

    .card-label {
        color: var(--text-muted);
        font-size: 0.9rem;
        font-weight: 600;
    }

    .summary-card strong {
        font-size: 1.7rem;
    }

    .card-description,
    .muted {
        color: var(--text-muted);
        font-size: 0.85rem;
    }

    .report-note {
        margin: 0.9rem 0 1.25rem;
    }

    .report-section {
        margin-bottom: 1rem;
    }

    .section-heading {
        margin-bottom: 1rem;
    }

        .section-heading h2 {
            margin: 0;
            font-size: 1.1rem;
        }

        .section-heading p {
            margin: 0.3rem 0 0;
        }

    .chart-wrap {
        width: 100%;
        overflow-x: auto;
    }

    .chart {
        display: block;
        width: 100%;
        min-width: 450px;
        height: auto;
    }

    .axis {
        stroke: var(--border-strong);
        stroke-width: 1;
    }

    .tick {
        font-size: 10px;
        fill: var(--text-muted);
    }

    .bar {
        fill: var(--blue);
        transition: fill 0.15s;
    }

        .bar:hover {
            fill: var(--blue-strong);
        }

    .table-wrap {
        overflow-x: auto;
    }

    table {
        width: 100%;
        border-collapse: collapse;
    }

    th,
    td {
        padding: 0.75rem 0.6rem;
        text-align: left;
        border-bottom: 1px solid var(--border);
    }

    th {
        color: var(--text-muted);
        font-size: 0.85rem;
        font-weight: 600;
    }

    tbody tr:last-child td {
        border-bottom: none;
    }

    .num {
        text-align: right;
    }

    .empty {
        color: var(--text-muted);
        margin: 0;
        padding: 1rem 0;
    }

    .updating {
        margin: 0 0 0.75rem;
    }

    .loading {
        text-align: center;
        padding: 2rem;
        color: var(--text-muted);
    }

    .alert-error {
        color: var(--error-text);
        background: var(--error-soft);
        border: 1px solid var(--error-border);
        border-radius: 8px;
        padding: 0.8rem 1rem;
    }

    @media (max-width: 650px) {
        .page-head {
            align-items: flex-start;
            flex-direction: column;
        }

        .summary-grid {
            grid-template-columns: 1fr;
        }

        .summary-card strong {
            font-size: 1.5rem;
        }
    }
</style>
