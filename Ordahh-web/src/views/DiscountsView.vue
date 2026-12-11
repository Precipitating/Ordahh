<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue'
import * as signalR from '@microsoft/signalr'
import { useApi } from '../composables/useApi'
import { readError, API_URL } from '../api'
import StaffNav from '../components/StaffNav.vue'

const { authFetch } = useApi()

const discounts = ref([])
const items = ref([])
const categories = ref([])
const loading = ref(true)
const error = ref('')
const actionError = ref('')
const busyId = ref(null)
const showExpired = ref(false)
const confirmDeleteId = ref(null)

// form: editingId === null means "adding"
const formOpen = ref(false)
const editingId = ref(null)
const form = ref(emptyForm())
const formError = ref('')
const saving = ref(false)
const nameInput = ref(null)

// Day numbers match the API: Sunday = 0 ... Saturday = 6 (bit i of DaysOfWeek)
const DAYS = [
        { day: 1, label: 'Mon' }, { day: 2, label: 'Tue' }, { day: 3, label: 'Wed' },
        { day: 4, label: 'Thu' }, { day: 5, label: 'Fri' }, { day: 6, label: 'Sat' },
        { day: 0, label: 'Sun' },
]

const STATUS_RANK = { Active: 0, Scheduled: 1, Disabled: 2, Expired: 3 }

// live updates: the API raises MenuChanged whenever a discount changes
const menuConnection = new signalR.HubConnectionBuilder()
        .withUrl(`${API_URL}/hubs/menu`)
        .withAutomaticReconnect()
        .build()

/** @type {ReturnType<typeof setTimeout> | undefined} */
let refreshTimer
/** @type {ReturnType<typeof setInterval> | undefined} */
let statusTimer

function emptyForm() {
        return {
            name: '',
            type: 'Percent',
            value: null,
            scope: 'menu',            // 'menu' | 'category' | 'item'
            menuItemId: null,
            categoryId: null,
            isEnabled: true,
            useDates: false,
            startsAt: '',             // datetime-local string, browser time
            endsAt: '',
            useRecurring: false,
            days: [],                 // none ticked = every day
            dailyStart: '',           // 'HH:MM', restaurant time
            dailyEnd: '',
        }
}

// ---- loading ----

async function loadDiscounts() {
        try {
            const response = await authFetch('/api/admin/discounts')
            if (!response.ok) throw new Error(`Server returned ${response.status}`)
            discounts.value = await response.json()
            error.value = ''
        } catch (e) {
            if (e.message !== 'Session expired') error.value = 'Could not load discounts.'
            console.error(e)
        } finally {
            loading.value = false
        }
}

async function loadMenu() {
        try {
            const [menuResponse, categoryResponse] = await Promise.all([
                authFetch('/api/admin/menu'),
                authFetch('/api/admin/categories'),
            ])
            if (menuResponse.ok) items.value = await menuResponse.json()
            if (categoryResponse.ok) categories.value = await categoryResponse.json()
        } catch (e) {
            console.error(e)
        }
}

function scheduleRefresh() {
        clearTimeout(refreshTimer)
        refreshTimer = setTimeout(() => {
            loadDiscounts()
            loadMenu()
        }, 500)
}

onMounted(async () => {
        menuConnection.on('MenuChanged', scheduleRefresh)
        menuConnection.onreconnected(scheduleRefresh)

        try {
            await menuConnection.start()
        } catch (e) {
            console.error('Live updates unavailable', e)
        }

        await Promise.all([loadDiscounts(), loadMenu()])

        // a Scheduled discount becomes Active (and an Active one Expired) with no change
        // to the data, so no event fires; re-check now and then
        statusTimer = setInterval(loadDiscounts, 60000)
})

onUnmounted(() => {
        clearTimeout(refreshTimer)
        clearInterval(statusTimer)
        menuConnection.stop()
})

watch(formOpen, async (open) => {
        if (!open) return
        await nextTick()
        nameInput.value?.focus()
})

// ---- list ----

const expiredCount = computed(() => discounts.value.filter(d => d.status === 'Expired').length)

const visibleDiscounts = computed(() =>
        discounts.value
            .filter(d => showExpired.value || d.status !== 'Expired')
            .sort((a, b) => STATUS_RANK[a.status] - STATUS_RANK[b.status] || b.id - a.id)
)

const activeCount = computed(() => discounts.value.filter(d => d.status === 'Active').length)

function fmtDate(iso) {
        return new Date(iso).toLocaleString(undefined, {
            month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit',
        })
}

function whenLines(d) {
        const lines = []
        if (d.startsAt && d.endsAt) lines.push(`${fmtDate(d.startsAt)} to ${fmtDate(d.endsAt)}`)
        else if (d.startsAt) lines.push(`From ${fmtDate(d.startsAt)}`)
        else if (d.endsAt) lines.push(`Until ${fmtDate(d.endsAt)}`)
        if (d.schedule) lines.push(d.schedule)
        return lines
}

function statusClass(status) {
        return {
            Active: 'badge-success',
            Scheduled: 'badge-info',
            Disabled: '',
            Expired: '',
        }[status] ?? ''
}

// ---- form helpers ----

const activeCategories = computed(() => categories.value.filter(c => !c.isArchived))

// items grouped by category for the <optgroup> picker; keep the current pick even if archived
const itemGroups = computed(() => {
        const groups = new Map()
        for (const i of items.value) {
            if (i.isArchived && i.id !== form.value.menuItemId) continue
            if (!groups.has(i.categoryName)) groups.set(i.categoryName, [])
            groups.get(i.categoryName).push(i)
        }
        return [...groups.entries()]
            .sort((a, b) => a[0].localeCompare(b[0]))
            .map(([name, list]) => ({ name, list }))
})

const selectedItem = computed(() =>
        form.value.scope === 'item' ? items.value.find(i => i.id === form.value.menuItemId) : null
)

const previewLabel = computed(() => {
        const v = Number(form.value.value)
        if (!v) return ''
        return form.value.type === 'Percent'
            ? `${+v.toFixed(2)}% off`
            : `$${v.toFixed(2)} off`
})

// what the selected item would cost, so staff can sanity-check the number
const previewPrice = computed(() => {
        const item = selectedItem.value
        const v = Number(form.value.value)
        if (!item || !v) return null

        const raw = form.value.type === 'Percent' ? item.price * (1 - v / 100) : item.price - v
        const rounded = Math.round((raw + Number.EPSILON) * 100) / 100
        return { original: item.price, now: Math.max(rounded, 0.01), floored: rounded < 0.01 }
})

function toLocalInput(iso) {
        if (!iso) return ''
        const d = new Date(iso)
        const p = (n) => String(n).padStart(2, '0')
        return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`
}

function toMinutes(hhmm) {
        const [h, m] = hhmm.split(':').map(Number)
        return h * 60 + m
}

function fromMinutes(minutes) {
        if (minutes == null) return ''
        const p = (n) => String(n).padStart(2, '0')
        return `${p(Math.floor(minutes / 60))}:${p(minutes % 60)}`
}

function formFrom(d) {
        const mask = d.daysOfWeek ?? 0
        return {
            name: d.name,
            type: d.type,
            value: d.value,
            scope: d.menuItemId != null ? 'item' : d.categoryId != null ? 'category' : 'menu',
            menuItemId: d.menuItemId,
            categoryId: d.categoryId,
            isEnabled: d.isEnabled,
            useDates: !!(d.startsAt || d.endsAt),
            startsAt: toLocalInput(d.startsAt),
            endsAt: toLocalInput(d.endsAt),
            useRecurring: mask !== 0 || d.dailyStartMinute != null,
            days: [0, 1, 2, 3, 4, 5, 6].filter(day => (mask & (1 << day)) !== 0),
            dailyStart: fromMinutes(d.dailyStartMinute),
            dailyEnd: fromMinutes(d.dailyEndMinute),
        }
}

function startAdd() {
        editingId.value = null
        form.value = emptyForm()
        formError.value = ''
        formOpen.value = true
}

function startEdit(d) {
        editingId.value = d.id
        form.value = formFrom(d)
        formError.value = ''
        formOpen.value = true
}

// copy as a new discount; dates are cleared because they are usually in the past
function startDuplicate(d) {
        editingId.value = null
        form.value = {
            ...formFrom(d),
            name: `${d.name} (copy)`.slice(0, 60),
            useDates: false,
            startsAt: '',
            endsAt: '',
        }
        formError.value = ''
        formOpen.value = true
}

function closeForm() {
        formOpen.value = false
}

function onScopeChange() {
        form.value.menuItemId = null
        form.value.categoryId = null
}

function buildPayload() {
        const f = form.value
        const useDaily = f.useRecurring
        const hasWindow = useDaily && f.dailyStart && f.dailyEnd

        return {
            name: f.name.trim(),
            type: f.type,
            value: Number(f.value),
            menuItemId: f.scope === 'item' ? f.menuItemId : null,
            categoryId: f.scope === 'category' ? f.categoryId : null,
            isEnabled: f.isEnabled,
            startsAt: f.useDates && f.startsAt ? new Date(f.startsAt).toISOString() : null,
            endsAt: f.useDates && f.endsAt ? new Date(f.endsAt).toISOString() : null,
            daysOfWeek: useDaily ? f.days.reduce((mask, day) => mask | (1 << day), 0) : 0,
            dailyStartMinute: hasWindow ? toMinutes(f.dailyStart) : null,
            dailyEndMinute: hasWindow ? toMinutes(f.dailyEnd) : null,
        }
}

// quick checks so obvious mistakes never reach the server; the API still re-checks everything
function checkForm() {
        const f = form.value
        if (!f.name.trim()) return 'Enter a name. Customers see it on the menu.'
        if (!f.value || Number(f.value) <= 0) return 'Enter the discount amount.'
        if (f.type === 'Percent' && (f.value < 1 || f.value > 90)) return 'Percent must be between 1 and 90.'
        if (f.type === 'FixedAmount' && (f.value < 0.01 || f.value > 1000)) return 'Amount must be between 0.01 and 1000.'
        if (f.scope === 'item' && f.menuItemId == null) return 'Choose which item the discount applies to.'
        if (f.scope === 'category' && f.categoryId == null) return 'Choose which category the discount applies to.'

        if (f.useDates) {
            if (f.startsAt && f.endsAt && new Date(f.endsAt) <= new Date(f.startsAt))
                return 'The end must be after the start.'
            if (f.endsAt && new Date(f.endsAt) <= new Date())
                return 'The end is already in the past.'
        }

        if (f.useRecurring) {
            if (!!f.dailyStart !== !!f.dailyEnd) return 'Set both a daily start and end time, or neither.'
            if (f.dailyStart && f.dailyStart === f.dailyEnd) return 'The daily start and end cannot be the same time.'
            if (f.days.length === 0 && !f.dailyStart) return 'Pick at least one day or a time window, or turn off the weekly schedule.'
        }
        return ''
}

async function submit() {
        if (saving.value) return

        formError.value = checkForm()
        if (formError.value) return

        saving.value = true
        try {
            const adding = editingId.value === null
            const response = await authFetch(
                adding ? '/api/admin/discounts' : `/api/admin/discounts/${editingId.value}`,
                {
                    method: adding ? 'POST' : 'PUT',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify(buildPayload()),
                })

            if (!response.ok) {
                formError.value = await readError(response, 'Could not save the discount.')
                return
            }

            closeForm()
            await loadDiscounts()
        } catch (e) {
            if (e.message !== 'Session expired') formError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            saving.value = false
        }
}

// ---- row actions ----

async function toggleEnabled(d) {
        if (busyId.value !== null) return
        busyId.value = d.id
        actionError.value = ''
        try {
            const response = await authFetch(`/api/admin/discounts/${d.id}/enabled`, {
                method: 'PATCH',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ isEnabled: !d.isEnabled }),
            })
            if (!response.ok) {
                actionError.value = await readError(response, 'Could not change the discount.')
                return
            }
            await loadDiscounts()
        } catch (e) {
            if (e.message !== 'Session expired') actionError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            busyId.value = null
        }
}

async function remove(d) {
        if (busyId.value !== null) return
        busyId.value = d.id
        actionError.value = ''
        try {
            const response = await authFetch(`/api/admin/discounts/${d.id}`, { method: 'DELETE' })
            if (!response.ok && response.status !== 404) {
                actionError.value = await readError(response, 'Could not delete the discount.')
                return
            }
            confirmDeleteId.value = null
            await loadDiscounts()
        } catch (e) {
            if (e.message !== 'Session expired') actionError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            busyId.value = null
        }
}
</script>

<template>
    <main class="staff">
        <StaffNav />

        <header class="page-head">
            <h1>Discounts</h1>
            <div class="toolbar">
                <label v-if="expiredCount > 0" class="check">
                    <input type="checkbox" v-model="showExpired" />
                    Show expired ({{ expiredCount }})
                </label>
                <button class="btn-primary" @click="startAdd">New discount</button>
            </div>
        </header>

        <p class="muted intro">
            {{ activeCount }} running now. When several discounts cover the same item, the customer
            gets the single best price; discounts never stack.
        </p>

        <p v-if="actionError" class="alert alert-error">{{ actionError }}</p>

        <p v-if="loading" class="loading">Loading...</p>
        <p v-else-if="error" class="alert alert-error">{{ error }}</p>
        <p v-else-if="visibleDiscounts.length === 0" class="card empty">
            No discounts yet. Use "New discount" to create a happy hour, a weekend special or a one-off promotion.
        </p>

        <div v-else class="table-wrap">
            <table>
                <thead>
                    <tr>
                        <th>Discount</th>
                        <th>Applies to</th>
                        <th>When</th>
                        <th>Status</th>
                        <th class="actions-col"></th>
                    </tr>
                </thead>
                <tbody>
                    <tr v-for="d in visibleDiscounts" :key="d.id" :class="{ dim: d.status === 'Expired' || d.status === 'Disabled' }">
                        <td class="name-cell">
                            <strong>{{ d.name }}</strong>
                            <span class="badge badge-accent">{{ d.label }}</span>
                        </td>
                        <td>{{ d.target }}</td>
                        <td>
                            <template v-if="whenLines(d).length">
                                <div v-for="line in whenLines(d)" :key="line">{{ line }}</div>
                                <small v-if="d.schedule" class="muted">Daily times are restaurant time</small>
                            </template>
                            <span v-else class="muted">Any time while on</span>
                        </td>
                        <td><span class="badge" :class="statusClass(d.status)">{{ d.status }}</span></td>
                        <td class="row-actions">
                            <template v-if="confirmDeleteId === d.id">
                                <span class="muted">Delete this discount?</span>
                                <button class="btn-danger btn-sm" :disabled="busyId !== null" @click="remove(d)">Delete</button>
                                <button class="btn-ghost btn-sm" @click="confirmDeleteId = null">Keep</button>
                            </template>
                            <template v-else>
                                <button class="btn-sm" @click="startEdit(d)">Edit</button>
                                <button v-if="d.status !== 'Expired'"
                                        class="btn-sm"
                                        :disabled="busyId !== null"
                                        @click="toggleEnabled(d)">
                                    {{ d.isEnabled ? 'Turn off' : 'Turn on' }}
                                </button>
                                <button class="btn-ghost btn-sm" @click="startDuplicate(d)">Duplicate</button>
                                <button class="btn-ghost btn-sm" :disabled="busyId !== null" @click="confirmDeleteId = d.id">Delete</button>
                            </template>
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>

        <!-- create / edit -->
        <Transition name="fade">
            <div v-if="formOpen" class="modal-backdrop" @click.self="closeForm" @keydown.esc="closeForm">
                <form class="modal card" role="dialog" aria-modal="true" aria-labelledby="discount-form-title"
                      @submit.prevent="submit">
                    <h2 id="discount-form-title">{{ editingId === null ? 'New discount' : 'Edit discount' }}</h2>

                    <label class="field">
                        Name (customers see this)
                        <input ref="nameInput" v-model="form.name" required maxlength="60" placeholder="Happy hour" />
                    </label>

                    <div class="row">
                        <label class="field">
                            Type
                            <select v-model="form.type">
                                <option value="Percent">Percent off</option>
                                <option value="FixedAmount">Amount off (per unit)</option>
                            </select>
                        </label>

                        <label class="field">
                            {{ form.type === 'Percent' ? 'Percent (1 to 90)' : 'Amount ($)' }}
                            <input v-model.number="form.value" type="number" required
                                   :min="form.type === 'Percent' ? 1 : 0.01"
                                   :max="form.type === 'Percent' ? 90 : 1000"
                                   :step="form.type === 'Percent' ? 1 : 0.01" />
                        </label>
                    </div>

                    <label class="field">
                        Applies to
                        <select v-model="form.scope" @change="onScopeChange">
                            <option value="menu">Whole menu</option>
                            <option value="category">A category</option>
                            <option value="item">One item</option>
                        </select>
                    </label>

                    <label v-if="form.scope === 'category'" class="field">
                        Category
                        <select v-model="form.categoryId" required>
                            <option :value="null" disabled>Choose a category</option>
                            <option v-for="c in activeCategories" :key="c.id" :value="c.id">{{ c.name }}</option>
                        </select>
                    </label>

                    <label v-if="form.scope === 'item'" class="field">
                        Item
                        <select v-model="form.menuItemId" required>
                            <option :value="null" disabled>Choose an item</option>
                            <optgroup v-for="g in itemGroups" :key="g.name" :label="g.name">
                                <option v-for="i in g.list" :key="i.id" :value="i.id">
                                    {{ i.name }} (${{ i.price.toFixed(2) }}){{ i.isArchived ? ' - archived' : '' }}
                                </option>
                            </optgroup>
                        </select>
                    </label>

                    <p v-if="previewLabel" class="preview">
                        Customers will see <strong>{{ form.name.trim() || 'Your discount' }} &middot; {{ previewLabel }}</strong>
                        <template v-if="previewPrice">
                            &mdash; ${{ previewPrice.original.toFixed(2) }} becomes
                            <strong>${{ previewPrice.now.toFixed(2) }}</strong>
                        </template>
                    </p>
                    <p v-if="previewPrice?.floored" class="alert alert-warning">
                        That is more than the item costs. It will sell for $0.01, the lowest price allowed.
                    </p>

                    <fieldset class="group">
                        <legend>
                            <label class="check">
                                <input type="checkbox" v-model="form.useDates" />
                                Only between certain dates
                            </label>
                        </legend>
                        <div v-if="form.useDates" class="row">
                            <label class="field">
                                Starts (blank = right away)
                                <input v-model="form.startsAt" type="datetime-local" />
                            </label>
                            <label class="field">
                                Ends (blank = no end)
                                <input v-model="form.endsAt" type="datetime-local" />
                            </label>
                        </div>
                    </fieldset>

                    <fieldset class="group">
                        <legend>
                            <label class="check">
                                <input type="checkbox" v-model="form.useRecurring" />
                                Repeat weekly (days and times)
                            </label>
                        </legend>
                        <template v-if="form.useRecurring">
                            <div class="days" role="group" aria-label="Days of the week">
                                <label v-for="d in DAYS" :key="d.day" class="day">
                                    <input type="checkbox" :value="d.day" v-model="form.days" />
                                    {{ d.label }}
                                </label>
                            </div>
                            <p class="hint">Leave every day unticked to run on all days.</p>

                            <div class="row">
                                <label class="field">
                                    From (restaurant time)
                                    <input v-model="form.dailyStart" type="time" />
                                </label>
                                <label class="field">
                                    To (restaurant time)
                                    <input v-model="form.dailyEnd" type="time" />
                                </label>
                            </div>
                            <p class="hint">
                                Leave both times blank for all day. An end earlier than the start runs
                                overnight, for example 22:00 to 02:00.
                            </p>
                        </template>
                    </fieldset>

                    <label class="check">
                        <input type="checkbox" v-model="form.isEnabled" />
                        Turned on (untick to keep it saved but switched off)
                    </label>

                    <p v-if="formError" class="alert alert-error">{{ formError }}</p>

                    <div class="form-actions">
                        <button type="button" @click="closeForm">Cancel</button>
                        <button type="submit" class="btn-primary" :disabled="saving">
                            {{ saving ? 'Saving...' : 'Save' }}
                        </button>
                    </div>
                </form>
            </div>
        </Transition>
    </main>
</template>

<style scoped>
    .intro {
        margin-bottom: var(--space-4);
    }

    .name-cell {
        display: grid;
        gap: 0.25rem;
        justify-items: start;
    }

    .actions-col {
        width: 1%;
    }

    .row-actions {
        display: flex;
        align-items: center;
        justify-content: flex-end;
        flex-wrap: nowrap;
        gap: var(--space-1);
        white-space: nowrap;
    }

    tr.dim td:not(.row-actions) {
        opacity: 0.6;
    }

    .modal-backdrop {
        position: fixed;
        inset: 0;
        z-index: 50;
        display: grid;
        place-items: start center;
        padding: var(--space-4);
        overflow-y: auto;
        background: rgba(31, 35, 40, 0.5);
        backdrop-filter: blur(2px);
    }

    .modal {
        display: grid;
        gap: var(--space-3);
        width: min(540px, 100%);
        margin: var(--space-5) 0;
        padding: var(--space-5);
        box-shadow: var(--shadow);
    }

        .modal h2,
        .modal .alert,
        .modal p {
            margin: 0;
        }

    .row {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: var(--space-3);
    }

    .group {
        display: grid;
        gap: var(--space-3);
        margin: 0;
        padding: var(--space-3);
        border: 1px solid var(--border);
        border-radius: var(--radius);
    }

        .group legend {
            padding: 0 var(--space-2);
        }

    .days {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-2);
    }

    .day {
        display: inline-flex;
        align-items: center;
        gap: 0.3rem;
        padding: 0.25rem 0.6rem;
        border: 1px solid var(--border-strong);
        border-radius: 999px;
        font-size: 0.9rem;
        cursor: pointer;
    }

        .day:has(input:checked) {
            background: var(--accent-soft);
            border-color: var(--accent);
        }

    .hint {
        color: var(--text-muted);
        font-size: 0.85rem;
    }

    .preview {
        padding: var(--space-2) var(--space-3);
        background: var(--accent-soft);
        border-radius: var(--radius-sm);
    }

    .form-actions {
        display: flex;
        justify-content: flex-end;
        gap: var(--space-2);
        margin-top: var(--space-2);
    }

    .fade-enter-active, .fade-leave-active {
        transition: opacity 0.2s;
    }

    .fade-enter-from, .fade-leave-to {
        opacity: 0;
    }

    @media (max-width: 560px) {
        .row {
            grid-template-columns: 1fr;
        }
    }
</style>