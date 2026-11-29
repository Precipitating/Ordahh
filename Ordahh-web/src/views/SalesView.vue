<script setup>
import { ref, computed, watch, onMounted } from 'vue'
import { useApi } from '../composables/useApi'
import StaffNav from '../components/StaffNav.vue'

const { authFetch } = useApi()

const days = ref(7)
const report = ref(null)
const loading = ref(true)
const error = ref('')

// the user can flip the range quickly; only the newest request may update the page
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
            if (e.message !== 'Session expired') error.value = 'Could not load the report.'
            console.error(e)
        } finally {
            if (mine === requestId) loading.value = false
        }
}

onMounted(load)
watch(days, load)

const averageOrder = computed(() =>
        report.value && report.value.orders > 0 ? report.value.revenue / report.value.orders : 0
)

// ---- the chart: plain SVG, no library ----
const W = 640
const H = 240
const PAD = { left: 52, right: 8, top: 12, bottom: 28 }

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

// with many days, label only some of them so the axis stays readable
const labelStep = computed(() => Math.ceil((report.value?.daily.length ?? 1) / 8))

// "2026-11-12" -> "Nov 12", parsed as UTC so the label never shifts a day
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
    <main>
        <StaffNav />
        <h1>Sales</h1>

        <div class="toolbar">
            <label>
                Period
                <select v-model.number="days">
                    <option :value="1">Today</option>
                    <option :value="7">Last 7 days</option>
                    <option :value="14">Last 14 days</option>
                    <option :value="30">Last 30 days</option>
                    <option :value="90">Last 90 days</option>
                </select>
            </label>
            <span v-if="loading && report" class="muted">Updating...</span>
        </div>

        <p v-if="loading && !report">Loading...</p>
        <p v-else-if="error" class="error">{{ error }}</p>

        <template v-else-if="report">
            <section class="cards">
                <div class="card">
                    <span class="card-label">Revenue</span>
                    <strong>{{ money(report.revenue) }}</strong>
                </div>
                <div class="card">
                    <span class="card-label">Orders</span>
                    <strong>{{ report.orders }}</strong>
                </div>
                <div class="card">
                    <span class="card-label">Average order</span>
                    <strong>{{ money(averageOrder) }}</strong>
                </div>
            </section>

            <p class="muted note">Only completed orders are counted, on the day they were completed. Days are UTC days.</p>

            <section>
                <h2>Revenue per day</h2>

                <p v-if="report.orders === 0" class="muted">No completed orders in this period.</p>

                <svg v-else :viewBox="`0 0 ${W} ${H}`" class="chart" role="img" aria-label="Revenue per day">
                    <!-- axes -->
                    <line :x1="PAD.left" :y1="H - PAD.bottom" :x2="W - PAD.right" :y2="H - PAD.bottom" class="axis" />
                    <line :x1="PAD.left" :y1="PAD.top" :x2="PAD.left" :y2="H - PAD.bottom" class="axis" />
                    <text :x="PAD.left - 6" :y="PAD.top + 8" text-anchor="end" class="tick">{{ money(maxRevenue) }}</text>
                    <text :x="PAD.left - 6" :y="H - PAD.bottom" text-anchor="end" class="tick">$0</text>

                    <g v-for="(bar, i) in bars" :key="bar.date">
                        <rect :x="bar.x" :y="bar.y" :width="bar.width" :height="bar.height" class="bar">
                            <title>{{ shortDate(bar.date) }}: {{ money(bar.revenue) }} from {{ bar.orders }} orders</title>
                        </rect>
                        <text v-if="i % labelStep === 0"
                              :x="bar.labelX"
                              :y="H - PAD.bottom + 16"
                              text-anchor="middle"
                              class="tick">
                            {{ shortDate(bar.date) }}
                        </text>
                    </g>
                </svg>
            </section>

            <section>
                <h2>Top items</h2>

                <p v-if="report.topItems.length === 0" class="muted">Nothing sold in this period.</p>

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
                                <td>{{ item.name }}</td>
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
    main {
        max-width: 900px;
        margin: 0 auto;
        padding: 1rem;
    }

    .toolbar {
        display: flex;
        align-items: center;
        gap: 1rem;
        margin-bottom: 1rem;
    }

        .toolbar select {
            margin-left: 0.5rem;
            padding: 0.4rem;
            font-size: 1rem;
            border: 1px solid #bbb;
            border-radius: 6px;
        }

    .cards {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(160px, 1fr));
        gap: 1rem;
    }

    .card {
        display: flex;
        flex-direction: column;
        gap: 0.25rem;
        padding: 1rem;
        background: #f5f5f5;
        border-radius: 8px;
    }

        .card strong {
            font-size: 1.6rem;
        }

    .card-label {
        color: #666;
        font-size: 0.9rem;
    }

    .note {
        margin: 0.5rem 0 1.5rem;
        font-size: 0.85rem;
    }

    h2 {
        font-size: 1.1rem;
        margin: 1.5rem 0 0.5rem;
    }

    .chart {
        width: 100%;
        height: auto;
        max-height: 320px;
    }

    .axis {
        stroke: #bbb;
        stroke-width: 1;
    }

    .tick {
        font-size: 10px;
        fill: #666;
    }

    .bar {
        fill: #1565c0;
    }

        .bar:hover {
            fill: #0d47a1;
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
        padding: 0.6rem 0.5rem;
        text-align: left;
        border-bottom: 1px solid #ddd;
    }

    .num {
        text-align: right;
    }

    .muted {
        color: #888;
    }

    .error {
        color: #b00020;
    }
</style>