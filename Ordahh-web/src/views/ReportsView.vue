<script setup>
import { ref, computed, onMounted } from 'vue'
import StaffNav from '../components/StaffNav.vue'
import OrderDetailPanel from '../components/OrderDetailPanel.vue'
import { readError } from '../api'
import { useApi } from '../composables/useApi'

const { authFetch } = useApi()

// yyyy-mm-dd in the browser's local time
const iso = (d) => d.toLocaleDateString('en-CA')

const weekAgo = new Date()
weekAgo.setDate(weekAgo.getDate() - 6)

const from = ref(iso(weekAgo))
const to = ref(iso(new Date()))

const sales = ref(null)
const activity = ref(null)
const loading = ref(true)
const error = ref('')
const selectedId = ref(null)
let seq = 0

const reasonLabels = {
        CustomerChangedMind: 'Customer changed their mind',
        KitchenError: 'Kitchen error',
        OutOfStock: 'Item out of stock',
        WrongOrder: 'Wrong or mistaken order',
        Duplicate: 'Duplicate order',
        Other: 'Other',
}

const money = (n) => `$${Number(n).toFixed(2)}`
const fmt = (iso) => (iso ? new Date(iso).toLocaleString() : '-')

const maxGross = computed(() =>
        Math.max(1, ...(sales.value?.days ?? []).map(d => d.gross))
)

function setRange(days) {
        const end = new Date()
        const start = new Date()
        start.setDate(end.getDate() - (days - 1))
        from.value = iso(start)
        to.value = iso(end)
        load()
}

async function load() {
        const mine = ++seq
        loading.value = true
        error.value = ''

        const params = new URLSearchParams({
            from: from.value,
            to: to.value,
            offsetMinutes: String(-new Date().getTimezoneOffset()),
        })

        try {
            const [salesRes, activityRes] = await Promise.all([
                authFetch(`/api/staff/reports/sales?${params}`),
                authFetch(`/api/staff/reports/activity?${params}`),
            ])
            if (mine !== seq) return

            if (!salesRes.ok) {
                error.value = await readError(salesRes, 'Could not load sales.')
                return
            }
            if (!activityRes.ok) {
                error.value = await readError(activityRes, 'Could not load staff activity.')
                return
            }

            sales.value = await salesRes.json()
            activity.value = await activityRes.json()
        } catch (e) {
            if (mine === seq && e.message !== 'Session expired') {
                error.value = 'Could not reach the server.'
            }
            console.error(e)
        } finally {
            if (mine === seq) loading.value = false
        }
}

onMounted(load)
</script>

<template>
    <main>
        <StaffNav />
        <h1>Reports</h1>

        <div class="range">
            <label>From <input type="date" v-model="from" /></label>
            <label>To <input type="date" v-model="to" /></label>
            <button :disabled="loading" @click="load">Show</button>
            <button @click="setRange(1)">Today</button>
            <button @click="setRange(7)">Last 7 days</button>
            <button @click="setRange(30)">Last 30 days</button>
        </div>

        <p v-if="error" class="error">{{ error }}</p>
        <p v-else-if="loading && !sales">Loading...</p>

        <div class="layout" :class="{ split: selectedId !== null }">
            <div v-if="sales && activity">
                <section>
                    <h2>Sales</h2>

                    <div class="stats">
                        <div class="big"><strong>{{ money(sales.net) }}</strong><span>net</span></div>
                        <div><strong>{{ money(sales.gross) }}</strong><span>gross</span></div>
                        <div><strong>{{ money(sales.refunded) }}</strong><span>refunded ({{ sales.refundedOrders }})</span></div>
                        <div><strong>{{ sales.paidOrders }}</strong><span>paid orders</span></div>
                        <div><strong>{{ money(sales.averageOrder) }}</strong><span>average order</span></div>
                        <div><strong>{{ sales.abandonedPayments }}</strong><span>unpaid, expired</span></div>
                    </div>

                    <p class="note">
                        Gross counts orders by the day they were paid. Refunds count on the day they completed,
                        so a refund can reduce a different day than its sale.
                    </p>

                    <h3>By day</h3>
                    <ul class="bars">
                        <li v-for="d in sales.days" :key="d.day">
                            <span class="day">{{ d.day }}</span>
                            <span class="bar"><span :style="{ width: (d.gross / maxGross * 100) + '%' }"></span></span>
                            <span class="value">{{ money(d.gross) }}</span>
                            <span class="muted">{{ d.orders }} orders
                            <template v-if="d.refunded > 0">
                                , {{ money(d.refunded) }} refunded
                            </template></span>
                        </li>
                    </ul>

                    <div class="two">
                        <div>
                            <h3>Top items</h3>
                            <p class="note">Paid orders only, excluding refunded ones.</p>
                            <p v-if="sales.topItems.length === 0" class="muted">No sales in this range.</p>
                            <table v-else>
                                <thead><tr><th>Item</th><th class="num">Sold</th><th class="num">Revenue</th></tr></thead>
                                <tbody>
                                    <tr v-for="t in sales.topItems" :key="t.menuItemId">
                                        <td>{{ t.name }}</td>
                                        <td class="num">{{ t.quantity }}</td>
                                        <td class="num">{{ money(t.revenue) }}</td>
                                    </tr>
                                </tbody>
                            </table>
                        </div>

                        <div>
                            <h3>Dine-in and takeaway</h3>
                            <table v-if="sales.byType.length">
                                <thead><tr><th>Type</th><th class="num">Orders</th><th class="num">Gross</th></tr></thead>
                                <tbody>
                                    <tr v-for="t in sales.byType" :key="t.orderType">
                                        <td>{{ t.orderType === 'DineIn' ? 'Dine-in' : 'Takeaway' }}</td>
                                        <td class="num">{{ t.orders }}</td>
                                        <td class="num">{{ money(t.gross) }}</td>
                                    </tr>
                                </tbody>
                            </table>
                            <p v-else class="muted">No sales in this range.</p>
                        </div>
                    </div>
                </section>

                <section>
                    <h2>Staff activity</h2>
                    <p class="note">
                        Counts what each signed-in staff member did in this range. A high number of cancellations
                        after preparing, or a lot of refund errors, is worth a conversation, not proof of anything.
                    </p>
                    <p v-if="activity.truncated" class="error">
                        Too many events for this range, so the numbers below are incomplete. Choose a shorter range.
                    </p>

                    <p v-if="activity.staff.length === 0" class="muted">No staff activity in this range.</p>
                    <table v-else>
                        <thead>
                            <tr>
                                <th>Staff</th>
                                <th class="num">Completed</th>
                                <th class="num">Cancelled</th>
                                <th class="num">After preparing</th>
                                <th class="num">Cancelled value</th>
                                <th class="num">Refunds</th>
                                <th class="num">Refund errors</th>
                                <th>Reasons</th>
                            </tr>
                        </thead>
                        <tbody>
                            <tr v-for="s in activity.staff" :key="s.actor">
                                <td>{{ s.actor }}</td>
                                <td class="num">{{ s.completed }}</td>
                                <td class="num">{{ s.cancelled }}</td>
                                <td class="num">{{ s.cancelledAfterPreparing }}</td>
                                <td class="num">{{ money(s.cancelledValue) }}</td>
                                <td class="num">{{ s.refundsRequested }}</td>
                                <td class="num" :class="{ bad: s.refundErrors > 0 }">{{ s.refundErrors }}</td>
                                <td class="muted">
                                    <span v-for="(count, reason) in s.reasons" :key="reason" class="reason">
                                        {{ reasonLabels[reason] ?? reason }}: {{ count }}
                                    </span>
                                </td>
                            </tr>
                        </tbody>
                    </table>

                    <h3>Recent cancellations</h3>
                    <p v-if="activity.recent.length === 0" class="muted">None in this range.</p>
                    <table v-else>
                        <thead>
                            <tr><th>Order</th><th>When</th><th>Who</th><th>Reason</th><th>Detail</th><th class="num">Value</th></tr>
                        </thead>
                        <tbody>
                            <tr v-for="c in activity.recent" :key="c.orderId + c.at"
                                :class="{ selected: c.orderId === selectedId }"
                                @click="selectedId = c.orderId">
                                <td>#{{ c.orderId }}</td>
                                <td>{{ fmt(c.at) }}</td>
                                <td>{{ c.actor }}</td>
                                <td>{{ reasonLabels[c.reason] ?? c.reason }}</td>
                                <td class="muted">{{ c.detail }}</td>
                                <td class="num">{{ money(c.orderTotal) }}</td>
                            </tr>
                        </tbody>
                    </table>
                </section>
            </div>

            <OrderDetailPanel v-if="selectedId !== null"
                              :order-id="selectedId"
                              @close="selectedId = null"
                              @open-order="id => (selectedId = id)"
                              @changed="load" />
        </div>
    </main>
</template>

<style scoped>
    main {
        max-width: 1400px;
        margin: 0 auto;
        padding: 1rem;
    }

    h2 {
        margin: 1.5rem 0 0.5rem;
    }

    h3 {
        margin: 1.25rem 0 0.25rem;
        font-size: 1.05rem;
    }

    .range {
        display: flex;
        flex-wrap: wrap;
        gap: 0.5rem;
        align-items: center;
        margin-bottom: 1rem;
    }

    .stats {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
        gap: 0.5rem;
        margin: 0.75rem 0;
    }

        .stats div {
            background: #f5f5f5;
            border-radius: 8px;
            padding: 0.6rem 0.8rem;
        }

        .stats strong {
            display: block;
            font-size: 1.3rem;
        }

        .stats span {
            color: #666;
            font-size: 0.85rem;
        }

        .stats .big {
            background: #e8f5e9;
        }

    .note {
        color: #666;
        font-size: 0.9rem;
        margin: 0.25rem 0 0.5rem;
    }

    .muted {
        color: #666;
        font-size: 0.9rem;
    }

    .error {
        color: #b00020;
    }

    .bad {
        color: #b00020;
        font-weight: 700;
    }

    .bars {
        list-style: none;
        padding: 0;
        margin: 0;
        display: grid;
        gap: 0.3rem;
    }

        .bars li {
            display: grid;
            grid-template-columns: 90px minmax(80px, 1fr) 80px minmax(0, 1.2fr);
            gap: 0.6rem;
            align-items: center;
        }

    .bar {
        display: block;
        background: #eee;
        border-radius: 4px;
        height: 14px;
        overflow: hidden;
    }

        .bar span {
            display: block;
            height: 100%;
            background: #1565c0;
        }

    .value {
        text-align: right;
        font-weight: 600;
    }

    .two {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(300px, 1fr));
        gap: 1.5rem;
    }

    .layout {
        display: grid;
        gap: 1rem;
        grid-template-columns: 1fr;
        align-items: start;
    }

        .layout.split {
            grid-template-columns: minmax(0, 1.5fr) minmax(320px, 1fr);
        }

    @media (max-width: 900px) {
        .layout.split {
            grid-template-columns: 1fr;
        }
    }

    table {
        width: 100%;
        border-collapse: collapse;
    }

    th, td {
        text-align: left;
        padding: 0.45rem 0.5rem;
        border-bottom: 1px solid #eee;
    }

    tbody tr {
        cursor: default;
    }

    tr.selected {
        background: #f0f6ff;
    }

    .num {
        text-align: right;
    }

    .reason {
        display: inline-block;
        margin-right: 0.75rem;
    }
</style>