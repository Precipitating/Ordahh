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
    <main class="staff">
        <StaffNav />

        <header class="page-head">
            <h1>Reports</h1>
        </header>

        <section class="card range">
            <label class="field">From <input type="date" v-model="from" /></label>
            <label class="field">To <input type="date" v-model="to" /></label>
            <button class="btn-primary" :disabled="loading" @click="load">Show</button>
            <span class="presets">
                <button class="btn-ghost" @click="setRange(1)">Today</button>
                <button class="btn-ghost" @click="setRange(7)">Last 7 days</button>
                <button class="btn-ghost" @click="setRange(30)">Last 30 days</button>
            </span>
        </section>

        <p v-if="error" class="alert alert-error">{{ error }}</p>
        <p v-else-if="loading && !sales" class="loading">Loading...</p>

        <div class="layout" :class="{ split: selectedId !== null }">
            <div v-if="sales && activity" class="content">
                <section>
                    <h2>Sales</h2>

                    <div class="stats">
                        <div class="stat primary"><strong>{{ money(sales.net) }}</strong><span>net</span></div>
                        <div class="stat"><strong>{{ money(sales.gross) }}</strong><span>gross</span></div>
                        <div class="stat"><strong>{{ money(sales.refunded) }}</strong><span>refunded ({{ sales.refundedOrders }})</span></div>
                        <div class="stat"><strong>{{ sales.paidOrders }}</strong><span>paid orders</span></div>
                        <div class="stat"><strong>{{ money(sales.averageOrder) }}</strong><span>average order</span></div>
                        <div class="stat"><strong>{{ money(sales.discountsGiven) }}</strong><span>discounts ({{ sales.discountedOrders }} orders)</span></div>
                        <div class="stat"><strong>{{ sales.abandonedPayments }}</strong><span>unpaid, expired</span></div>
                    </div>

                    <p class="muted note">
                        Gross counts orders by the day they were paid. Refunds count on the day they completed,
                        so a refund can reduce a different day than its sale.
                    </p>

                    <div class="card">
                        <h3>By day</h3>
                        <ul class="bars">
                            <li v-for="d in sales.days" :key="d.day">
                                <span class="day">{{ d.day }}</span>
                                <span class="bar"><span :style="{ width: (d.gross / maxGross * 100) + '%' }"></span></span>
                                <span class="value">{{ money(d.gross) }}</span>
                                <span class="muted">
                                    {{ d.orders }} orders
                                    <template v-if="d.refunded > 0">
                                        , {{ money(d.refunded) }} refunded
                                    </template>
                                </span>
                            </li>
                        </ul>
                    </div>

                    <div class="two">
                        <div>
                            <h3>Top items</h3>
                            <p class="muted">Paid orders only, excluding refunded ones.</p>
                            <p v-if="sales.topItems.length === 0" class="card empty">No sales in this range.</p>
                            <div v-else class="table-wrap">
                                <table>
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
                        </div>

                        <template v-if="sales.byDiscount.length">
                            <h3>Discounts used</h3>
                            <p class="muted">Paid orders, including ones refunded later.</p>
                            <div class="table-wrap">
                                <table>
                                    <thead><tr><th>Discount</th><th class="num">Units</th><th class="num">Given</th></tr></thead>
                                    <tbody>
                                        <tr v-for="d in sales.byDiscount" :key="d.name">
                                            <td>{{ d.name }}</td>
                                            <td class="num">{{ d.units }}</td>
                                            <td class="num">{{ money(d.amount) }}</td>
                                        </tr>
                                    </tbody>
                                </table>
                            </div>
                        </template>

                        <div>
                            <h3>Dine-in and takeaway</h3>
                            <p v-if="sales.byType.length === 0" class="card empty">No sales in this range.</p>
                            <div v-else class="table-wrap">
                                <table>
                                    <thead><tr><th>Type</th><th class="num">Orders</th><th class="num">Gross</th></tr></thead>
                                    <tbody>
                                        <tr v-for="t in sales.byType" :key="t.orderType">
                                            <td>{{ t.orderType === 'DineIn' ? 'Dine-in' : 'Takeaway' }}</td>
                                            <td class="num">{{ t.orders }}</td>
                                            <td class="num">{{ money(t.gross) }}</td>
                                        </tr>
                                    </tbody>
                                </table>
                            </div>
                        </div>
                    </div>
                </section>

                <section>
                    <h2>Staff activity</h2>
                    <p class="muted">
                        Counts what each signed-in staff member did in this range. A high number of cancellations
                        after preparing, or a lot of refund errors, is worth a conversation, not proof of anything.
                    </p>
                    <p v-if="activity.truncated" class="alert alert-error">
                        Too many events for this range, so the numbers below are incomplete. Choose a shorter range.
                    </p>

                    <p v-if="activity.staff.length === 0" class="card empty">No staff activity in this range.</p>
                    <div v-else class="table-wrap">
                        <table>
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
                                    <td><strong>{{ s.actor }}</strong></td>
                                    <td class="num">{{ s.completed }}</td>
                                    <td class="num">{{ s.cancelled }}</td>
                                    <td class="num">{{ s.cancelledAfterPreparing }}</td>
                                    <td class="num">{{ money(s.cancelledValue) }}</td>
                                    <td class="num">{{ s.refundsRequested }}</td>
                                    <td class="num" :class="{ bad: s.refundErrors > 0 }">{{ s.refundErrors }}</td>
                                    <td>
                                        <span v-for="(count, reason) in s.reasons" :key="reason" class="badge reason">
                                            {{ reasonLabels[reason] ?? reason }}: {{ count }}
                                        </span>
                                    </td>
                                </tr>
                            </tbody>
                        </table>
                    </div>

                    <h3 class="recent-title">Recent cancellations</h3>
                    <p v-if="activity.recent.length === 0" class="card empty">None in this range.</p>
                    <div v-else class="table-wrap">
                        <table class="clickable">
                            <thead>
                                <tr><th>Order</th><th>When</th><th>Who</th><th>Reason</th><th>Detail</th><th class="num">Value</th></tr>
                            </thead>
                            <tbody>
                                <tr v-for="c in activity.recent" :key="c.orderId + c.at"
                                    :class="{ selected: c.orderId === selectedId }"
                                    @click="selectedId = c.orderId">
                                    <td><strong>#{{ c.orderId }}</strong></td>
                                    <td>{{ fmt(c.at) }}</td>
                                    <td>{{ c.actor }}</td>
                                    <td>{{ reasonLabels[c.reason] ?? c.reason }}</td>
                                    <td class="muted">{{ c.detail }}</td>
                                    <td class="num">{{ money(c.orderTotal) }}</td>
                                </tr>
                            </tbody>
                        </table>
                    </div>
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
    .range {
        display: flex;
        flex-wrap: wrap;
        align-items: flex-end;
        gap: var(--space-3);
        margin-bottom: var(--space-4);
    }

    .presets {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-1);
        margin-left: auto;
    }

    .content > section {
        margin-bottom: var(--space-6);
    }

    h2 {
        margin-bottom: var(--space-3);
    }

    h3 {
        margin: var(--space-5) 0 var(--space-2);
        font-size: 1.05rem;
    }

    .note {
        margin: var(--space-3) 0;
    }

    .recent-title {
        margin-top: var(--space-5);
    }

    .bars {
        display: grid;
        gap: var(--space-2);
        margin: 0;
        padding: 0;
        list-style: none;
    }

        .bars li {
            display: grid;
            grid-template-columns: 90px minmax(80px, 1fr) 80px minmax(0, 1.2fr);
            gap: var(--space-3);
            align-items: center;
        }

    .day {
        color: var(--text-muted);
        font-size: 0.9rem;
    }

    .bar {
        display: block;
        height: 14px;
        overflow: hidden;
        border-radius: 999px;
        background: var(--surface-2);
        border: 1px solid var(--border);
    }

        .bar span {
            display: block;
            height: 100%;
            border-radius: 999px;
            background: var(--accent);
        }

    .value {
        font-weight: 700;
        text-align: right;
        font-variant-numeric: tabular-nums;
    }

    @media (max-width: 640px) {
        .bars li {
            grid-template-columns: 80px minmax(60px, 1fr) 70px;
        }

            .bars li .muted {
                display: none;
            }
    }

    .two {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(300px, 1fr));
        gap: var(--space-5);
    }

    .reason {
        margin: 0 var(--space-1) var(--space-1) 0;
    }
</style>