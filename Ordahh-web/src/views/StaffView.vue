
<script setup>
import { ref, onMounted, onUnmounted, computed } from 'vue'
import * as signalR from '@microsoft/signalr'
import { API_URL, readError } from '../api'
import { useRouter } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import StaffNav from '../components/StaffNav.vue'
import CancelDialog from '../components/CancelDialog.vue'
import { useApi } from '../composables/useApi'

const orders = ref([])
const loading = ref(true)
const error = ref('')
const auth = useAuthStore()
const router = useRouter()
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
    <main>
        <StaffNav />

        <div class="toolbar">
            <label>
                <input type="checkbox" v-model="showClosed" />
                Show completed and cancelled
            </label>
        </div>

        <p v-if="statusError" class="error">
            {{ statusError }}
        </p>

        <p v-if="refundError" class="error">
            {{ refundError }}
        </p>

        <p v-if="refundSuccess" class="success">
            {{ refundSuccess }}
        </p>

        <p v-if="loading">Loading...</p>
        <p v-else-if="error">{{ error }}</p>
        <p v-else-if="orders.length === 0">No orders yet.</p>

        <div v-if="!loading" class="board">
            <section v-for="col in visibleColumns"
                     :key="col.status"
                     class="column">
                <h2>
                    {{ col.title }}
                    <span class="count">
                        {{ ordersByStatus[col.status].length }}
                    </span>
                </h2>

                <p v-if="ordersByStatus[col.status].length === 0"
                   class="empty">
                    Nothing here
                </p>

                <section v-for="order in ordersByStatus[col.status]"
                         :key="order.id"
                         class="order"
                         :class="`status-${order.status}`">
                    <h3>
                        <span class="where"
                              :class="order.orderType === 'DineIn'
                                ? 'where-table'
                                : 'where-takeaway'">
                            {{
                                order.orderType === 'DineIn'
                                ? `Table ${order.tableLabel}`
                                : 'Takeaway'
                            }}
                        </span>

                        <span class="order-no">#{{ order.id }}</span>
                        <span class="status">{{ order.status }}</span>
                    </h3>

                    <p v-if="order.customerName" class="who">
                        {{ order.customerName }}
                    </p>

                    <p class="time">
                        {{ timeAgo(order.createdAt) }}
                    </p>

                    <ul>
                        <li v-for="line in order.items"
                            :key="line.menuItemId">
                            {{ line.quantity }}x {{ line.name }}
                        </li>
                    </ul>

                    <p>
                        <strong>Total: ${{ order.total.toFixed(2) }}</strong>
                    </p>

                    <!-- Refund information -->
                    <div v-if="order.status === 'Cancelled' && order.paidAt"
                         class="refund-info">
                        <p>
                            <strong>Refund status:</strong>

                            <span :class="`refund-${order.refundStatus || 'none'}`">
                                {{ order.refundStatus || (order.refundId ? 'Unknown' : 'Not submitted') }}
                            </span>
                        </p>

                        <p v-if="order.refundedAt">
                            <strong>Refunded:</strong>
                            {{ new Date(order.refundedAt).toLocaleString() }}
                        </p>

                        <p v-if="order.refundId" class="refund-id">
                            Refund ID: {{ order.refundId }}
                        </p>

                        <button v-if="canRetryRefund(order)"
                                class="retry-refund"
                                :disabled="refundingId !== null"
                                @click="retryRefund(order)">
                            {{
                                refundingId === order.id
                                    ? 'Retrying...'
                                    : 'Retry refund'
                            }}
                        </button>
                    </div>

                    <div class="actions">
                        <button v-for="next in transitions[order.status] ?? []"
                                :key="next"
                                :class="`btn-${next}`"
                                :disabled="updatingId !== null"
                                @click="changeStatus(order, next)">
                            {{ actionLabels[next] ?? next }}
                        </button>
                    </div>
                </section>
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
    main {
        max-width: 1400px;
        margin: 0 auto;
        padding: 1rem;
    }

    .board {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(280px, 1fr));
        gap: 1rem;
        align-items: start;
        margin-top: 1rem;
    }

    .column {
        background: #f5f5f5;
        border-radius: 8px;
        padding: 0.75rem;
    }

        .column h2 {
            margin: 0 0 0.75rem;
            font-size: 1.1rem;
        }

    .count {
        margin-left: 0.4rem;
        padding: 0 0.5rem;
        border-radius: 999px;
        background: #ddd;
        font-size: 0.85rem;
    }

    .toolbar {
        display: flex;
        align-items: center;
        justify-content: space-between;
    }

    .empty {
        color: #888;
        text-align: center;
        margin: 1rem 0;
    }

    .order {
        background: #fff;
        border: 1px solid #ddd;
        border-left: 6px solid #9e9e9e;
        border-radius: 6px;
        padding: 0.75rem 1rem;
        margin-bottom: 1rem;
    }

        .order h3 {
            margin: 0;
        }

    .status {
        font-size: 0.9rem;
        margin-left: 0.5rem;
        color: #666;
    }

    .time {
        color: #666;
        margin: 0.25rem 0;
    }

    ul {
        padding-left: 1.2rem;
    }

    .where {
        padding: 0.1rem 0.6rem;
        border-radius: 999px;
        font-size: 1rem;
        font-weight: 700;
    }

    .where-table {
        background: #e3f2fd;
        color: #0d47a1;
    }

    .where-takeaway {
        background: #fff3e0;
        color: #e65100;
    }

    .order-no {
        margin-left: 0.5rem;
        color: #666;
        font-size: 0.9rem;
    }

    .who {
        margin: 0.25rem 0;
        font-weight: 600;
    }

    .error {
        color: #b00020;
    }

    .success {
        color: #2e7d32;
    }

    /* Status colours on the card */
    .status-Received {
        border-left-color: #e65100;
    }

    .status-Preparing {
        border-left-color: #1565c0;
    }

    .status-Completed {
        border-left-color: #2e7d32;
        opacity: 0.75;
    }

    .status-Cancelled {
        border-left-color: #9e9e9e;
    }

    /* Status colours on the label */
    .status-Received .status {
        color: #e65100;
    }

    .status-Preparing .status {
        color: #1565c0;
    }

    .status-Completed .status {
        color: #2e7d32;
    }

    .status-Cancelled .status {
        color: #757575;
    }

    /* Refund information */
    .refund-info {
        background: #f5f5f5;
        border: 1px solid #ddd;
        border-radius: 6px;
        padding: 0.6rem 0.75rem;
        margin-top: 0.75rem;
    }

        .refund-info p {
            margin: 0.25rem 0;
        }

    .refund-id {
        font-size: 0.8rem;
        color: #666;
        overflow-wrap: anywhere;
    }

    .refund-succeeded {
        color: #2e7d32;
        font-weight: 700;
    }

    .refund-failed {
        color: #b00020;
        font-weight: 700;
    }

    .refund-pending {
        color: #e65100;
        font-weight: 700;
    }

    .refund-none {
        color: #666;
    }

    .retry-refund {
        min-height: 40px;
        margin-top: 0.5rem;
        padding: 0.4rem 1rem;
        background: #b00020;
        color: white;
        border: none;
        border-radius: 6px;
        font-weight: 600;
        cursor: pointer;
    }

        .retry-refund:hover {
            filter: brightness(1.1);
        }

        .retry-refund:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }

    /* Action buttons */
    .actions {
        display: flex;
        flex-wrap: wrap;
        gap: 0.75rem;
        margin-top: 0.75rem;
    }

        .actions button {
            min-height: 48px;
            min-width: 120px;
            padding: 0.5rem 1.25rem;
            font-size: 1rem;
            font-weight: 600;
            border: 2px solid transparent;
            border-radius: 8px;
            color: #fff;
            cursor: pointer;
            transition: filter 0.1s, transform 0.05s;
        }

        .actions .btn-Preparing {
            background: #1565c0;
        }

        .actions .btn-Completed {
            background: #2e7d32;
        }

        /* Destructive action */
        .actions .btn-Cancelled {
            background: transparent;
            color: #b00020;
            border-color: #b00020;
        }

        .actions button:hover {
            filter: brightness(1.1);
        }

        .actions button:active {
            transform: scale(0.97);
        }

        .actions button:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }
</style>
