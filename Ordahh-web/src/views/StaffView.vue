<script setup>
import { ref, onMounted, onUnmounted, computed } from 'vue'
import * as signalR from '@microsoft/signalr'
import { API_URL, readError } from '../api'
import { useAuthStore } from '../stores/auth'
import StaffNav from '../components/StaffNav.vue'
import CancelDialog from '../components/CancelDialog.vue'
import { useApi } from '../composables/useApi'

const orders = ref([])
const loading = ref(true)
const error = ref('')
const auth = useAuthStore()
const { authFetch } = useApi()

const connection = new signalR.HubConnectionBuilder()
            .withUrl(`${API_URL}/hubs/orders`, {
                accessTokenFactory: () => auth.token
            })
            .withAutomaticReconnect()
            .build()

const showClosed = ref(false)
const now = ref(Date.now())
let clockTimer

const rtf = new Intl.RelativeTimeFormat('en', {
            numeric: 'auto',
            style: 'short'
})

const transitions = {
            Received: ['Preparing', 'Cancelled'],
            Preparing: ['Completed', 'Cancelled'],
            Completed: [],
            Cancelled: [],
}

const updatingId = ref(null)
const statusError = ref('')
const cancelTarget = ref(null)

const refundingId = ref(null)
const refundError = ref('')
const refundSuccess = ref('')

const actionLabels = {
            Preparing: 'Start preparing',
            Completed: 'Complete',
            Cancelled: 'Cancel',
}

const columns = [
            { status: 'Received', title: 'New', closed: false },
            { status: 'Preparing', title: 'In progress', closed: false },
            { status: 'Completed', title: 'Completed', closed: true },
            { status: 'Cancelled', title: 'Cancelled', closed: true },
]

// Only show closed columns when checkbox is ticked
const visibleColumns = computed(() =>
            columns.filter(c => showClosed.value || !c.closed)
)

// One bucket of orders per status
const ordersByStatus = computed(() => {
            const groups = {}

            for (const c of columns) groups[c.status] = []

            for (const o of orders.value) {
                if (groups[o.status]) groups[o.status].push(o)
            }

            // Active columns: oldest first; closed: newest first
            for (const c of columns) {
                if (!c.closed) groups[c.status].reverse()
            }

            return groups
})

function canRetryRefund(order) {
            return order.status === 'Cancelled' &&
                !!order.paidAt &&
                (!order.refundId || ['failed', 'canceled'].includes(order.refundStatus))
}

function refundTone(order) {
            if (order.refundStatus === 'succeeded') return 'badge-success'
            if (['pending', 'requires_action'].includes(order.refundStatus)) return 'badge-warning'
            return 'badge-danger'
}

function refundText(order) {
            return order.refundStatus || (order.refundId ? 'Unknown' : 'Not submitted')
}

function actionClass(next) {
            if (next === 'Cancelled') return 'btn-danger-outline'
            if (next === 'Completed') return 'btn-success'
            return 'btn-primary'
}

// an order that has been open for more than 15 minutes
function isLate(order) {
            return ['Received', 'Preparing'].includes(order.status) &&
                now.value - new Date(order.createdAt).getTime() > 15 * 60000
}

// Convert an ISO timestamp into a human-friendly relative time string
function timeAgo(iso) {
            const then = new Date(iso)
            const minutes = Math.floor((now.value - then.getTime()) / 60000)

            if (minutes < 1) return 'just now'
            if (minutes < 60) return rtf.format(-minutes, 'minute')

            const hours = Math.floor(minutes / 60)
            if (hours < 24) return rtf.format(-hours, 'hour')

            const days = Math.floor(hours / 24)
            if (days < 7) return rtf.format(-days, 'day')

            const options = { month: 'short', day: 'numeric' }

            if (then.getFullYear() !== new Date(now.value).getFullYear()) {
                options.year = 'numeric'
            }

            return then.toLocaleDateString('en', options)
}

onMounted(() => {
            // Keep relative times current
            clockTimer = setInterval(() => {
                now.value = Date.now()
            }, 30000)

            connection.onreconnecting(() => {
                console.log('Reconnecting to SignalR hub...')
            })

            connection.onreconnected(() => {
                console.log('Reconnected to SignalR hub')
                fetchSite()
            })

            connection.onclose(() => {
                console.log('Disconnected from SignalR hub')
            })

            connection.on('OrderCreated', (order) => {
                const exists = orders.value.some(o => o.id === order.id)
                if (exists) return

                orders.value.unshift(order)
            })

            connection.on('StatusUpdated', (updated) => {
                const index = orders.value.findIndex(o => o.id === updated.id)

                if (index !== -1) {
                    orders.value[index] = updated
                }
            })

            fetchSite()

            connection.start()
                .then(() => console.log('Connected to SignalR hub'))
                .catch(err => console.error('Error connecting to SignalR hub:', err))
})

onUnmounted(() => {
            clearInterval(clockTimer)
            connection.stop()
})

// Fetch orders from the server
async function fetchSite() {
            try {
                const response = await authFetch('/api/orders')

                if (!response.ok) {
                    throw new Error(`Server returned ${response.status}`)
                }

                orders.value = await response.json()
                error.value = ''
            } catch (e) {
                if (e.message !== 'Session expired') {
                    error.value = 'Could not load orders.'
                }

                console.error(e)
            } finally {
                loading.value = false
            }
}

// Cancelling opens the dialog (a reason is required); other moves go straight through
function changeStatus(order, newStatus) {
            if (newStatus === 'Cancelled') {
                statusError.value = ''
                cancelTarget.value = order
                return
            }

            sendStatus(order, newStatus)
}

async function confirmCancel({ reason, note }) {
            const order = cancelTarget.value
            if (!order) return

            const ok = await sendStatus(order, 'Cancelled', { reason, note })
            if (ok) cancelTarget.value = null
}

async function sendStatus(order, newStatus, extra = {}) {
            if (updatingId.value !== null) return false

            updatingId.value = order.id
            statusError.value = ''

            try {
                const response = await authFetch(`/api/orders/${order.id}/status`, {
                    method: 'PATCH',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ status: newStatus, ...extra }),
                })

                if (!response.ok) {
                    statusError.value = await readError(
                        response,
                        'Could not update the order.'
                    )
                    return false
                }

                const updated = await response.json()
                const index = orders.value.findIndex(o => o.id === updated.id)

                if (index !== -1) {
                    orders.value[index] = updated
                }

                return true
            } catch (e) {
                if (e.message !== 'Session expired') {
                    statusError.value = 'Could not reach the server.'
                }

                console.error(e)
                return false
            } finally {
                updatingId.value = null
            }
}

// Retry a failed Stripe refund
async function retryRefund(order) {
            if (refundingId.value !== null) return

            if (!confirm(`Retry the refund for order #${order.id}?`)) return

            refundingId.value = order.id
            refundError.value = ''
            refundSuccess.value = ''

            try {
                const response = await authFetch(`/api/orders/${order.id}/refund`, {
                    method: 'POST'
                })

                if (!response.ok) {
                    refundError.value = await readError(
                        response,
                        'Could not retry the refund.'
                    )
                    return
                }

                refundSuccess.value = `Refund retry submitted for order #${order.id}.`

                await fetchSite()
            } catch (e) {
                if (e.message !== 'Session expired') {
                    refundError.value = 'Could not reach the server.'
                }

                console.error(e)
            } finally {
                refundingId.value = null
            }
}
</script>

<template>
    <main class="staff">
        <StaffNav />

        <header class="page-head">
            <h1>Orders</h1>
            <label class="check">
                <input type="checkbox" v-model="showClosed" />
                Show completed and cancelled
            </label>
        </header>

        <p v-if="statusError && !cancelTarget" class="alert alert-error">{{ statusError }}</p>
        <p v-if="refundError" class="alert alert-error">{{ refundError }}</p>
        <p v-if="refundSuccess" class="alert alert-success">{{ refundSuccess }}</p>

        <p v-if="loading" class="loading">Loading...</p>
        <p v-else-if="error" class="alert alert-error">{{ error }}</p>
        <p v-else-if="orders.length === 0" class="empty">No orders yet. New orders appear here as they come in.</p>

        <div v-if="!loading" class="board">
            <section v-for="col in visibleColumns" :key="col.status" class="column">
                <h2>
                    {{ col.title }}
                    <span class="count">{{ ordersByStatus[col.status].length }}</span>
                </h2>

                <p v-if="ordersByStatus[col.status].length === 0" class="empty">Nothing here</p>

                <article v-for="order in ordersByStatus[col.status]"
                         :key="order.id"
                         class="order"
                         :class="`status-${order.status}`">
                    <header class="order-head">
                        <span class="where"
                              :class="order.orderType === 'DineIn' ? 'where-table' : 'where-takeaway'">
                            {{ order.orderType === 'DineIn' ? `Table ${order.tableLabel}` : 'Takeaway' }}
                        </span>
                        <span class="order-no">#{{ order.id }}</span>
                        <span class="time" :class="{ late: isLate(order) }">{{ timeAgo(order.createdAt) }}</span>
                    </header>

                    <p v-if="order.customerName" class="who">{{ order.customerName }}</p>

                    <ul class="lines">
                        <li v-for="line in order.items" :key="line.menuItemId">
                            <span class="qty">{{ line.quantity }}&times;</span>{{ line.name }}
                        </li>
                    </ul>

                    <p class="total">Total <strong>${{ order.total.toFixed(2) }}</strong></p>

                    <!-- Refund information -->
                    <div v-if="order.status === 'Cancelled' && order.paidAt" class="refund-info">
                        <div class="refund-row">
                            <span class="muted">Refund</span>
                            <span class="badge" :class="refundTone(order)">{{ refundText(order) }}</span>
                        </div>

                        <p v-if="order.refundedAt" class="muted">
                            Refunded {{ new Date(order.refundedAt).toLocaleString() }}
                        </p>

                        <p v-if="order.refundId" class="mono muted">{{ order.refundId }}</p>

                        <button v-if="canRetryRefund(order)"
                                class="btn-danger btn-sm"
                                :disabled="refundingId !== null"
                                @click="retryRefund(order)">
                            {{ refundingId === order.id ? 'Retrying...' : 'Retry refund' }}
                        </button>
                    </div>

                    <div class="actions">
                        <button v-for="next in transitions[order.status] ?? []"
                                :key="next"
                                :class="actionClass(next)"
                                :disabled="updatingId !== null"
                                @click="changeStatus(order, next)">
                            {{ actionLabels[next] ?? next }}
                        </button>
                    </div>
                </article>
            </section>
        </div>

        <CancelDialog v-if="cancelTarget"
                      :order="cancelTarget"
                      :busy="updatingId !== null"
                      :error="statusError"
                      @confirm="confirmCancel"
                      @close="cancelTarget = null" />
    </main>
</template>

<style scoped>
    .board {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(300px, 1fr));
        gap: var(--space-4);
        align-items: start;
    }

    .column {
        padding: var(--space-3);
        background: var(--column-bg);
        border-radius: var(--radius-lg);
    }

        .column h2 {
            display: flex;
            align-items: center;
            gap: var(--space-2);
            margin: 0 0 var(--space-3);
            padding: 0 var(--space-1);
            font-size: 0.85rem;
            letter-spacing: 0.06em;
            text-transform: uppercase;
            color: var(--text-muted);
        }

    .count {
        padding: 0 0.55rem;
        border-radius: 999px;
        background: var(--surface);
        color: var(--text);
        font-size: 0.8rem;
        font-weight: 700;
    }

    .order {
        margin-bottom: var(--space-3);
        padding: var(--space-3) var(--space-4);
        background: var(--surface);
        border: 1px solid var(--border);
        border-left: 5px solid var(--stripe, var(--border-strong));
        border-radius: var(--radius);
        box-shadow: var(--shadow-sm);
    }

    .status-Received {
        --stripe: var(--warning);
    }

    .status-Preparing {
        --stripe: var(--info);
    }

    .status-Completed {
        --stripe: var(--success);
    }

    .status-Cancelled {
        --stripe: var(--border-strong);
    }

    .status-Completed, .status-Cancelled {
        background: var(--surface-2);
    }

    .order-head {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--space-2);
    }

    .where {
        padding: 0.15rem 0.7rem;
        border-radius: 999px;
        font-size: 0.95rem;
        font-weight: 700;
    }

    .where-table {
        background: var(--info-soft);
        color: var(--info);
    }

    .where-takeaway {
        background: var(--accent-soft);
        color: var(--accent-hover);
    }

    .order-no {
        color: var(--text-muted);
        font-size: 0.9rem;
    }

    .time {
        margin-left: auto;
        color: var(--text-muted);
        font-size: 0.85rem;
    }

        .time.late {
            color: var(--danger);
            font-weight: 700;
        }

    .who {
        margin: var(--space-2) 0 0;
        font-weight: 600;
    }

    .lines {
        margin: var(--space-2) 0;
        padding: 0;
        list-style: none;
    }

        .lines li {
            padding: 0.15rem 0;
        }

    .qty {
        display: inline-block;
        min-width: 2rem;
        color: var(--text-muted);
        font-weight: 700;
    }

    .total {
        margin: 0 0 var(--space-2);
        color: var(--text-muted);
        font-size: 0.9rem;
    }

        .total strong {
            color: var(--text);
            font-size: 1rem;
        }

    .refund-info {
        margin-top: var(--space-2);
        padding: var(--space-2) var(--space-3);
        background: var(--surface-2);
        border: 1px solid var(--border);
        border-radius: var(--radius-sm);
    }

        .refund-info p {
            margin: var(--space-1) 0 0;
        }

        .refund-info button {
            margin-top: var(--space-2);
        }

    .refund-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
    }

    .actions {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-2);
        margin-top: var(--space-3);
    }

        .actions button {
            flex: 1 1 120px;
            min-height: 48px;
            font-size: 1rem;
        }
</style>