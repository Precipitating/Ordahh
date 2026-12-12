<script setup>
import { ref, onMounted, computed, watch, onUnmounted } from 'vue'
import * as signalR from '@microsoft/signalr'
import { useCartStore } from '../stores/cart'
import MenuItem from '../components/MenuItem.vue'
import { useRecentOrdersStore } from '../stores/recentOrders'
import { API_URL, readError } from '../api'
import { useRoute } from 'vue-router'
import { useNow, formatEnds } from '../composables/useDeals'
import { useCustomerStore } from '../stores/customer'

const cart = useCartStore()
const account = useCustomerStore()
const now = useNow()
const dealEnds = (d) => formatEnds(d.endsAt, now.value)
const menu = ref([])
const recent = useRecentOrdersStore()
const loading = ref(true)
const error = ref('')
const submitting = ref(false)
const orderError = ref('')
const search = ref('')
const selectedCategory = ref(null)
const confirmation = ref(null)
const route = useRoute()
const tableFromLink = typeof route.query.table === 'string' ? route.query.table.slice(0, 10) : ''
const orderType = ref(tableFromLink ? 'DineIn' : null)
const tableLabel = ref(tableFromLink)
const customerName = ref(account.profile?.displayName?.slice(0, 40) ?? '')

// the cart drawer opens by itself on screens at least this wide; set to 0 to open it on phones too
const AUTO_OPEN_MIN_WIDTH = 901

const cartOpen = ref(false)
const showDrawer = computed(() => cartOpen.value && cart.items.length > 0)

// open when an item is added, and go away when the cart empties
watch(() => cart.totalItems, (now, before) => {
        if (now === 0) {
            cartOpen.value = false
            return
        }
        if (now > before && window.innerWidth >= AUTO_OPEN_MIN_WIDTH) {
            cartOpen.value = true
        }
})

function onKeydown(e) {
        if (e.key === 'Escape' && showDrawer.value) cartOpen.value = false
}

// one key per checkout attempt, reused if the same cart is retried after a lost response
let attemptKey = null
watch(() => cart.items, () => { attemptKey = null }, { deep: true })

async function loadMenu() {
    try {
        const response = await fetch(`${API_URL}/api/menu`)
        if (!response.ok) throw new Error(`Server returned ${response.status}`)
        menu.value = await response.json()
        error.value = ''
        cart.syncWithMenu(menu.value)
        scheduleExpiryRefresh()
    } catch (e) {
        // on a background refresh, keep showing the old menu instead of an error
        if (menu.value.length === 0) error.value = 'Could not load the menu.'
        console.error(e)
    } finally {
        loading.value = false
    }
}

const connection = new signalR.HubConnectionBuilder()
    .withUrl(`${API_URL}/hubs/menu`)
    .withAutomaticReconnect()
    .build()

// several changes in a burst (a rush of orders) should cause one refetch
let refreshTimer
function scheduleRefresh() {
    clearTimeout(refreshTimer)
    refreshTimer = setTimeout(loadMenu, 500)
}

// a discount can end while the page is open: refetch just after the soonest end
let expiryTimer
function scheduleExpiryRefresh() {
    clearTimeout(expiryTimer)
    const ends = menu.value
        .flatMap(c => c.items)
        .map(i => (i.discountEndsAt ? new Date(i.discountEndsAt).getTime() : null))
        .filter(t => t !== null && t > Date.now())
    if (ends.length === 0) return

    const wait = Math.min(...ends) - Date.now() + 1500
    // far-off ends are covered by the poll below
    if (wait < 2 * 60 * 60 * 1000) expiryTimer = setTimeout(loadMenu, wait)
}

// discounts can also START while the page is open, and the menu does not say when,
// so check every minute while the tab is visible and again when the customer comes back
const POLL_MS = 60 * 1000
let pollTimer
function onVisible() {
    if (document.visibilityState === 'visible') loadMenu()
}

// if the selected category disappears (all its items archived), go back to "All"
watch(menu, (m) => {
    if (selectedCategory.value !== null && !m.some(c => c.id === selectedCategory.value)) {
        selectedCategory.value = null
    }
})

onMounted(async () => {
    window.addEventListener('keydown', onKeydown)
    document.addEventListener('visibilitychange', onVisible)
    pollTimer = setInterval(onVisible, POLL_MS)

    connection.on('MenuChanged', scheduleRefresh)
    connection.onreconnected(loadMenu)   // events sent while disconnected were missed

    // connect first, then load, so a change in between can't be missed
    try {
        await connection.start()
    } catch (e) {
        console.error('Live menu unavailable', e)
    }
    await loadMenu()
})

onUnmounted(() => {
    window.removeEventListener('keydown', onKeydown)
    document.removeEventListener('visibilitychange', onVisible)
    clearInterval(pollTimer)
    clearTimeout(refreshTimer)
    clearTimeout(expiryTimer)
    connection.stop()
})


const reshapeList = (list) => {
    return {
        items: list.map(item => ({
            menuItemId: item.id,
            quantity: item.quantity,
            expectedUnitPrice: item.price,
        })),
    }
}

const filteredMenu = computed(() => {
        const term = search.value.trim().toLowerCase()

        // 1. category
        const categories = selectedCategory.value === null
            ? menu.value
            : menu.value.filter(c => c.id === selectedCategory.value)

        // 2. no search text: the category result is the answer
        if (term === '') return categories

        // 3. otherwise search within those categories
        return categories
            .map(category => ({
                ...category,
                items: category.items.filter(item =>
                    item.name.toLowerCase().includes(term) ||
                    (item.description ?? '').toLowerCase().includes(term))
            }))
            .filter(category => category.items.length > 0)
})

const totalMenuItems = computed(() =>
        menu.value.reduce((count, category) => count + category.items.length, 0)
)

const payLabel = computed(() =>
        submitting.value ? 'Opening payment...' : `Pay $${cart.total.toFixed(2)}`
)

// every discount currently running, one chip each
const deals = computed(() => {
    const byName = new Map()
    for (const category of menu.value) {
        for (const item of category.items) {
            if (item.discountName && !byName.has(item.discountName)) {
                byName.set(item.discountName, {
                    name: item.discountName,
                    label: item.discountLabel,
                    endsAt: item.discountEndsAt,
                })
            }
        }
    }
    return [...byName.values()]
})

const confirmationSaved = computed(() =>
    (confirmation.value?.items ?? []).reduce(
        (sum, l) => l.originalUnitPrice != null
            ? sum + (Math.round(l.originalUnitPrice * 100) - Math.round(l.unitPrice * 100)) * l.quantity
            : sum,
        0
    ) / 100
)

function retryLoad() {
        loading.value = true
        error.value = ''
        loadMenu()
}


async function placeOrder() {
        if (submitting.value || cart.items.length === 0) return

        // validate first, so a mistake never leaves a blank tab behind
        if (!orderType.value) {
            orderError.value = 'Choose dine in or takeaway.'
            return
        }

        submitting.value = true
        orderError.value = ''
        confirmation.value = null

        // a tab opened after an await is blocked as a popup, so open it now, inside the click
        const paymentWindow = window.open('about:blank', '_blank')
        let handedOff = false

        try {
            attemptKey ??= crypto.randomUUID()

            const response = await fetch(`${API_URL}/api/orders`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    'Idempotency-Key': attemptKey,
                    ...(account.isLoggedIn ? { Authorization: `Bearer ${account.token}` } : {}),
                },
                body: JSON.stringify({
                    ...reshapeList(cart.items),
                    orderType: orderType.value,
                    tableLabel: orderType.value === 'DineIn' ? tableLabel.value : null,
                    customerName: orderType.value === 'Takeaway' ? customerName.value : '',
                }),
            })

            if (response.status === 429) {
                orderError.value = 'Too many orders from this device. Please wait a minute and try again.'
                return
            }

            if (response.status === 409) {
                // a price or the stock changed: say so, then refresh so the cart shows what is true now
                orderError.value = await readError(response, 'Something in your order changed. Please review it.')
                attemptKey = null
                await loadMenu()
                return
            }

            if (!response.ok) {
                orderError.value = await readError(response, 'The order was rejected.')
                return
            }

            confirmation.value = await response.json()
            recent.add(confirmation.value)
            cart.clear()
            attemptKey = null

            const url = confirmation.value.paymentUrl
            if (url) {
                if (paymentWindow) {
                    paymentWindow.opener = null    // the payment page gets no handle back to this one
                    paymentWindow.location.href = url
                    handedOff = true
                } else {
                    window.location.href = url     // popup blocked: pay in this tab instead
                }
            }
        } catch (e) {
            orderError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            if (!handedOff) paymentWindow?.close()   // also runs after every early return above
            submitting.value = false
        }
}
</script>

<template>
    <main class="menu-page" :class="{ 'has-drawer': showDrawer }">
        <header class="page-top">
            <h1>Menu</h1>
            <div class="acct-bar">
                <RouterLink class="acct-link" :to="account.isLoggedIn ? '/account' : ''">
                    {{ account.isLoggedIn ? 'Account' : '' }}
                </RouterLink>
                <RouterLink class="acct-link" :to="account.isLoggedIn ? '/account/orders' : '/account/login'">
                    {{ account.isLoggedIn ? 'My orders' : 'Sign in' }}
                </RouterLink>
                <button v-if="account.isLoggedIn" class="acct-link"
                        @click="account.logout(); customerName = ''">
                    Sign out
                </button>
            </div>
            <p v-if="tableFromLink" class="table-note">Ordering for table {{ tableFromLink }}</p>

            <div class="search">
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true">
                    <circle cx="11" cy="11" r="7" />
                    <path d="m20 20-3.5-3.5" />
                </svg>
                <input v-model="search" class="search-input" type="search"
                       placeholder="Search dishes" aria-label="Search the menu" />
            </div>
        </header>

        <div v-if="deals.length" class="deals" role="region" aria-label="Current deals">
            <span v-for="d in deals" :key="d.name" class="deal-chip">
                {{ d.name }} &middot; {{ d.label }}
                <small v-if="dealEnds(d)" aria-live="off">{{ dealEnds(d) }}</small>
            </span>
        </div>

        <div class="menu-grid">
            <!-- category tabs -->
            <div v-if="menu.length" class="categories-wrap">
                <div class="categories" role="group" aria-label="Menu categories">
                    <h2>Categories</h2>
                    <ul class="cat-list">
                        <li>
                            <button class="cat-btn" :class="{ active: selectedCategory === null }"
                                    :aria-pressed="selectedCategory === null"
                                    @click="selectedCategory = null">
                                <span>All</span>
                                <span class="cat-count">{{ totalMenuItems }}</span>
                            </button>
                        </li>
                        <li v-for="category in menu" :key="category.id">
                            <button class="cat-btn" :class="{ active: selectedCategory === category.id }"
                                    :aria-pressed="selectedCategory === category.id"
                                    @click="selectedCategory = category.id">
                                <span>{{ category.name }}</span>
                                <span class="cat-count">{{ category.items.length }}</span>
                            </button>
                        </li>
                    </ul>
                </div>
            </div>

            <!-- dishes -->
            <section class="menu-col" aria-live="polite">
                <ul v-if="loading" class="items" aria-label="Loading the menu">
                    <li v-for="n in 6" :key="n"><div class="skeleton"></div></li>
                </ul>

                <div v-else-if="error" class="notice notice-error">
                    {{ error }}
                    <button class="ghost-btn" @click="retryLoad">Try again</button>
                </div>

                <p v-else-if="filteredMenu.length === 0" class="empty">
                    <template v-if="search.trim()">
                        Nothing matches "{{ search.trim() }}". Try another word, or pick All.
                    </template>
                    <template v-else>
                        The menu is empty right now.
                    </template>
                </p>

                <template v-else>
                    <section v-for="category in filteredMenu" :key="category.id" class="category">
                        <h2 class="cat-heading">
                            {{ category.name }}
                            <span class="cat-heading-count">{{ category.items.length }}</span>
                        </h2>
                        <ul class="items">
                            <li v-for="item in category.items" :key="item.id">
                                <MenuItem :item="item" @add="cart.add" />
                            </li>
                        </ul>
                    </section>
                </template>

                <section v-if="recent.orders.length" class="recent">
                    <h3>Your recent orders</h3>
                    <ul>
                        <li v-for="o in recent.orders" :key="o.code">
                            <RouterLink :to="`/track/${o.code}`">
                                ${{ Number(o.total).toFixed(2) }} &middot; {{ new Date(o.placedAt).toLocaleString() }}
                            </RouterLink>
                        </li>
                    </ul>
                    <button class="ghost-btn" @click="recent.clear()">Clear list</button>
                </section>
            </section>
        </div>

        <!-- dims the menu behind the drawer on small screens -->
        <Transition name="fade">
            <div v-if="showDrawer" class="scrim" @click="cartOpen = false"></div>
        </Transition>

        <!-- the cart: slides in from the right when an item is added -->
        <Transition name="drawer">
            <aside v-if="showDrawer" class="drawer" role="complementary" aria-label="Your order">
                <header class="drawer-head">
                    <h2 class="cart-title">
                        Your order
                        <span class="count-badge">{{ cart.totalItems }}</span>
                    </h2>
                    <span class="head-total">${{ cart.total.toFixed(2) }}</span>
                    <button class="close-btn" aria-label="Hide your order" @click="cartOpen = false">&times;</button>
                </header>

                <div class="drawer-scroll">
                    <ul class="cart-lines">
                        <li v-for="line in cart.items" :key="line.id" class="cart-line">
                            <div class="line-info">
                                <span class="line-name">{{ line.name }}</span>
                                <span v-if="line.unavailable" class="line-error">No longer available. Please remove it.</span>
                                <span v-if="line.discountName && !line.unavailable" class="tag tag-deal">
                                    {{ line.discountName }} &middot; {{ line.discountLabel }}
                                </span>
                                <span v-if="line.lowStock && !line.unavailable" class="tag tag-low">Low stock</span>
                            </div>
                            <span class="line-price">
                                <s v-if="line.originalPrice != null" class="was">${{ (line.originalPrice * line.quantity).toFixed(2) }}</s>
                                ${{ (line.price * line.quantity).toFixed(2) }}
                            </span>

                            <div class="stepper" role="group" :aria-label="`Quantity of ${line.name}`">
                                <button class="step-btn" aria-label="Decrease quantity"
                                        @click="cart.setQuantity(line.id, line.quantity - 1)">
                                    &minus;
                                </button>
                                <span class="qty-num">{{ line.quantity }}</span>
                                <button class="step-btn" aria-label="Increase quantity"
                                        :disabled="line.quantity >= line.max"
                                        @click="cart.setQuantity(line.id, line.quantity + 1)">
                                    +
                                </button>
                            </div>
                        </li>
                    </ul>

                    <div v-if="cart.savings > 0" class="savings">
                        <p class="sum-row"><span>Subtotal</span><span>${{ cart.subtotal.toFixed(2) }}</span></p>
                        <p class="sum-row"><span>Discounts</span><span>-${{ cart.savings.toFixed(2) }}</span></p>
                    </div>

                    <p class="cart-total">
                        <span>Total</span>
                        <strong>${{ cart.total.toFixed(2) }}</strong>
                    </p>

                    <fieldset class="details">
                        <legend class="sr-only">Order details</legend>

                        <div class="segmented" role="radiogroup" aria-label="How would you like your order?">
                            <label>
                                <input type="radio" v-model="orderType" value="DineIn" />
                                <span>Dine in</span>
                            </label>
                            <label>
                                <input type="radio" v-model="orderType" value="Takeaway" />
                                <span>Takeaway</span>
                            </label>
                        </div>

                        <label v-if="orderType === 'DineIn'" class="detail-field">
                            Table
                            <input v-model="tableLabel" maxlength="10" placeholder="e.g. 12" />
                        </label>

                        <label v-if="orderType === 'Takeaway'" class="detail-field">
                            Name for pickup
                            <input v-model="customerName" maxlength="40" />
                        </label>

                        <button class="pay-btn"
                                :disabled="submitting || cart.items.some(l => l.unavailable)"
                                @click="placeOrder">
                            {{ payLabel }}
                        </button>

                        <button class="ghost-btn" @click="cart.clear()">Clear cart</button>
                    </fieldset>

                    <p v-if="orderError" class="notice notice-error">{{ orderError }}</p>
                </div>
            </aside>
        </Transition>

        <!-- reopen the cart after hiding it, and the way in on small screens -->
        <Transition name="pop">
            <button v-if="cart.items.length > 0 && !showDrawer" class="cart-fab" @click="cartOpen = true">
                <span :key="cart.totalItems" class="fab-label">View order &middot; {{ cart.totalItems }}</span>
                <strong>${{ cart.total.toFixed(2) }}</strong>
            </button>
        </Transition>

        <!-- shown after an order is placed; the cart is empty by then, so the drawer has gone -->
        <Transition name="toast">
            <div v-if="confirmation" class="toast" role="status">
                <div class="toast-text">
                    <strong>Order placed</strong>
                    <span>Total ${{ confirmation.total.toFixed(2) }}</span>
                    <span v-if="confirmationSaved > 0" class="toast-saved">You saved ${{ confirmationSaved.toFixed(2) }}</span>
                    <RouterLink :to="`/track/${confirmation.trackingCode}`">Track your order</RouterLink>
                </div>
                <button class="toast-close" aria-label="Dismiss" @click="confirmation = null">&times;</button>
            </div>
        </Transition>
    </main>
</template>



<style scoped>
    /* colours: use the app's design tokens when they exist, with these as fallbacks */
    .menu-page {
        --drawer-w: 400px;
        --m-bg: var(--bg, #f7f5f2);
        --m-surface: var(--surface, #ffffff);
        --m-surface-2: var(--surface-2, #faf9f7);
        --m-border: var(--border, #e7e2da);
        --m-border-strong: var(--border-strong, #d6cfc4);
        --m-text: var(--text, #1f2328);
        --m-muted: var(--text-muted, #6b6560);
        --m-accent: var(--accent, #c2410c);
        --m-accent-hover: var(--accent-hover, #9a3412);
        --m-accent-soft: var(--accent-soft, #ffedd5);
        --m-ring: var(--accent-ring, rgba(194, 65, 12, 0.3));
        --m-danger: var(--danger, #b91c1c);
        --m-danger-soft: var(--danger-soft, #fee2e2);
        --m-success: var(--success, #15803d);
        --m-success-soft: var(--success-soft, #dcfce7);
        --m-warning: var(--warning, #b45309);
        --m-warning-soft: var(--warning-soft, #fef3c7);
        --m-on-accent: var(--on-accent, #fff);
        --m-danger-border: var(--danger-border, #fecaca);
        --m-danger-text: var(--danger-text, #991b1b);
        --m-success-border: var(--success-border, #bbf7d0);
        --m-success-text: var(--success-text, #166534);
        max-width: 1320px;
        margin: 0 auto;
        padding: 1.5rem 1rem 6rem;
        color: var(--m-text);
        transition: padding-right 0.28s cubic-bezier(0.2, 0.8, 0.2, 1);
    }

        /* header and search */
        .menu-page .page-top {
            display: grid;
            gap: 0.75rem;
            margin-bottom: 1.5rem;
            justify-items: center;
            text-align: center;
        }

            .menu-page .page-top h1 {
                margin: 0;
                font-size: clamp(1.75rem, 3vw, 2.25rem);
                letter-spacing: -0.02em;
            }

        .menu-page .table-note {
            width: fit-content;
            margin: 0;
            padding: 0.25rem 0.85rem;
            border-radius: 999px;
            background: var(--m-accent-soft);
            color: var(--m-accent-hover);
            font-size: 0.9rem;
            font-weight: 600;
        }

        .menu-page .search {
            position: relative;
            max-width: 520px;
            width: 100%;
            margin: 0 auto;
        }

            .menu-page .search svg {
                position: absolute;
                top: 50%;
                left: 1rem;
                width: 1.1rem;
                height: 1.1rem;
                color: var(--m-muted);
                transform: translateY(-50%);
                pointer-events: none;
            }

        .menu-page .search-input {
            width: 100%;
            min-height: 48px;
            padding: 0.65rem 1rem 0.65rem 2.75rem;
            border: 1px solid var(--m-border-strong);
            border-radius: 999px;
            background: var(--m-surface);
            color: var(--m-text);
            font: inherit;
            font-size: 1rem;
        }

            .menu-page .search-input:focus {
                outline: none;
                border-color: var(--m-accent);
                box-shadow: 0 0 0 3px var(--m-ring);
            }

        /* two columns: categories and dishes (the cart is a drawer) */
        .menu-page .menu-grid {
            display: grid;
            grid-template-columns: 230px minmax(0, 1fr);
            gap: 1.5rem;
            align-items: start;
        }

        /* category tabs: a rounded block on the left */
        .menu-page .categories-wrap {
            position: sticky;
            top: 1rem;
        }

        .menu-page .categories {
            padding: 0.75rem;
            background: var(--m-surface);
            border: 1px solid var(--m-border);
            border-radius: 22px;
            box-shadow: 0 6px 20px rgba(31, 35, 40, 0.06);
        }

            .menu-page .categories h2 {
                margin: 0;
                padding: 0.5rem 0.85rem 0.75rem;
                color: var(--m-muted);
                font-size: 0.75rem;
                letter-spacing: 0.08em;
                text-transform: uppercase;
            }

        .menu-page .cat-list {
            display: grid;
            gap: 0.25rem;
            margin: 0;
            padding: 0;
            list-style: none;
        }

            .menu-page .cat-list li {
                padding: 0;
                border: none;
            }

        .menu-page .cat-btn {
            display: flex;
            align-items: center;
            justify-content: space-between;
            gap: 0.5rem;
            width: 100%;
            min-height: 44px;
            padding: 0.55rem 0.85rem;
            border: 1px solid transparent;
            border-radius: 14px;
            background: transparent;
            color: var(--m-text);
            font: inherit;
            font-weight: 600;
            text-align: left;
            cursor: pointer;
            transition: background 0.12s, color 0.12s;
        }

            .menu-page .cat-btn:hover:not(:disabled) {
                background: var(--m-surface-2);
                border-color: transparent;
                color: var(--m-text);
            }

            .menu-page .cat-btn.active,
            .menu-page .cat-btn.active:hover:not(:disabled) {
                background: var(--m-accent);
                border-color: var(--m-accent);
                color: var(--m-on-accent);
            }

        .menu-page .cat-count {
            min-width: 1.6rem;
            padding: 0 0.5rem;
            border-radius: 999px;
            background: var(--m-surface-2);
            color: var(--m-muted);
            font-size: 0.78rem;
            font-weight: 700;
            text-align: center;
        }

        .menu-page .cat-btn.active .cat-count {
            background: color-mix(in srgb, var(--m-on-accent) 25%, transparent);
            color: var(--m-on-accent);
        }

        /* dishes */
        .menu-page .category + .category {
            margin-top: 2rem;
        }

        .menu-page .cat-heading {
            display: flex;
            align-items: baseline;
            gap: 0.6rem;
            margin: 0 0 0.85rem;
            font-size: 1.35rem;
            letter-spacing: -0.01em;
        }

        .menu-page .cat-heading-count {
            color: var(--m-muted);
            font-size: 0.9rem;
            font-weight: 600;
        }

        .menu-page .items {
            display: grid;
            grid-template-columns: repeat(auto-fill, minmax(290px, 1fr));
            gap: 1rem;
            margin: 0;
            padding: 0;
            list-style: none;
        }

            .menu-page .items li {
                padding: 0;
                border: none;
            }

        .menu-page .skeleton {
            height: 116px;
            border-radius: 18px;
            background: linear-gradient(90deg, var(--m-surface-2) 25%, var(--m-border) 37%, var(--m-surface-2) 63%);
            background-size: 400% 100%;
            animation: shimmer 1.3s ease infinite;
        }

    @keyframes shimmer {
        0% {
            background-position: 100% 0;
        }

        100% {
            background-position: 0 0;
        }
    }

    .menu-page .empty {
        padding: 3rem 1rem;
        color: var(--m-muted);
        text-align: center;
    }

    /* recent orders, below the menu */
    .menu-page .recent {
        margin-top: 2.5rem;
        padding: 1rem 1.25rem;
        background: var(--m-surface);
        border: 1px solid var(--m-border);
        border-radius: 18px;
    }

        .menu-page .recent h3 {
            margin: 0 0 0.5rem;
            font-size: 0.8rem;
            letter-spacing: 0.06em;
            text-transform: uppercase;
            color: var(--m-muted);
        }

        .menu-page .recent ul {
            margin: 0;
            padding: 0;
            list-style: none;
        }

        .menu-page .recent li {
            padding: 0.3rem 0;
            border: none;
            font-size: 0.95rem;
        }

    /* the cart drawer */
    .menu-page .drawer {
        position: fixed;
        top: 0;
        right: 0;
        bottom: 0;
        z-index: 30;
        display: flex;
        flex-direction: column;
        width: min(var(--drawer-w), 100vw);
        background: var(--m-surface);
        border-left: 1px solid var(--m-border);
        border-radius: 26px 0 0 26px;
        box-shadow: -12px 0 40px rgba(31, 35, 40, 0.14);
    }

    .menu-page .drawer-head {
        display: flex;
        align-items: center;
        gap: 0.75rem;
        padding: 1.1rem 1.25rem;
        border-bottom: 1px solid var(--m-border);
    }

    .menu-page .cart-title {
        display: flex;
        align-items: center;
        gap: 0.6rem;
        margin: 0;
        font-size: 1.25rem;
    }

    .menu-page .count-badge {
        min-width: 1.7rem;
        padding: 0 0.55rem;
        border-radius: 999px;
        background: var(--m-accent);
        color: var(--m-on-accent);
        font-size: 0.85rem;
        font-weight: 700;
        text-align: center;
    }

    .menu-page .head-total {
        margin-left: auto;
        font-weight: 700;
        font-variant-numeric: tabular-nums;
    }

    .menu-page .close-btn {
        display: grid;
        place-items: center;
        width: 36px;
        min-height: 36px;
        padding: 0;
        border: none;
        border-radius: 50%;
        background: var(--m-surface-2);
        color: var(--m-muted);
        font: inherit;
        font-size: 1.4rem;
        line-height: 1;
        cursor: pointer;
    }

        .menu-page .close-btn:hover:not(:disabled) {
            background: var(--m-border);
            border-color: transparent;
            color: var(--m-text);
        }

    .menu-page .drawer-scroll {
        flex: 1;
        padding: 1rem 1.25rem 1.5rem;
        overflow-y: auto;
    }

    .menu-page .cart-lines {
        margin: 0;
        padding: 0;
        list-style: none;
    }

    .menu-page .cart-line {
        display: grid;
        grid-template-columns: 1fr auto;
        gap: 0.5rem 0.75rem;
        align-items: start;
        padding: 0.85rem 0;
        border-bottom: 1px solid var(--m-border);
    }

        .menu-page .cart-line:first-child {
            padding-top: 0;
        }

    .menu-page .line-info {
        display: grid;
        gap: 0.25rem;
        justify-items: start;
    }

    .menu-page .line-name {
        font-weight: 600;
        line-height: 1.3;
    }

    .menu-page .line-price {
        font-weight: 700;
        font-variant-numeric: tabular-nums;
    }

    .menu-page .line-error {
        color: var(--m-danger);
        font-size: 0.85rem;
    }

    .menu-page .tag {
        display: inline-block;
        padding: 0.1rem 0.55rem;
        border-radius: 999px;
        font-size: 0.75rem;
        font-weight: 700;
    }

    .menu-page .tag-low {
        background: var(--m-warning-soft);
        color: var(--m-warning);
    }

    .menu-page .stepper {
        display: inline-flex;
        align-items: center;
        overflow: hidden;
        border: 1px solid var(--m-border-strong);
        border-radius: 999px;
    }

    .menu-page .step-btn {
        width: 34px;
        min-height: 34px;
        padding: 0;
        border: none;
        border-radius: 0;
        background: transparent;
        color: var(--m-text);
        font: inherit;
        font-size: 1.1rem;
        font-weight: 600;
        cursor: pointer;
    }

        .menu-page .step-btn:hover:not(:disabled) {
            background: var(--m-surface-2);
            border-color: transparent;
        }

        .menu-page .step-btn:disabled {
            opacity: 0.35;
            cursor: not-allowed;
        }

    .menu-page .qty-num {
        min-width: 1.8rem;
        font-weight: 700;
        text-align: center;
        font-variant-numeric: tabular-nums;
    }

    .menu-page .cart-total {
        display: flex;
        align-items: baseline;
        justify-content: space-between;
        margin: 1rem 0;
        font-size: 1.1rem;
    }

        .menu-page .cart-total strong {
            font-size: 1.4rem;
        }

    .menu-page .details {
        display: grid;
        gap: 0.85rem;
        margin: 0;
        padding: 0;
        border: none;
    }

    .menu-page .segmented {
        display: grid;
        grid-template-columns: 1fr 1fr;
        padding: 4px;
        border: 1px solid var(--m-border);
        border-radius: 999px;
        background: var(--m-surface-2);
    }

        .menu-page .segmented label {
            position: relative;
            display: block;
            cursor: pointer;
        }

        .menu-page .segmented input {
            position: absolute;
            inset: 0;
            width: 100%;
            height: 100%;
            margin: 0;
            opacity: 0;
            cursor: pointer;
        }

        .menu-page .segmented span {
            display: block;
            padding: 0.55rem 0.75rem;
            border-radius: 999px;
            color: var(--m-muted);
            font-size: 0.95rem;
            font-weight: 600;
            text-align: center;
            transition: background 0.12s, color 0.12s;
        }

        .menu-page .segmented input:checked + span {
            background: var(--m-surface);
            color: var(--m-accent-hover);
            box-shadow: 0 1px 3px rgba(31, 35, 40, 0.15);
        }

        .menu-page .segmented input:focus-visible + span {
            outline: 3px solid var(--m-ring);
            outline-offset: 1px;
        }

    .menu-page .detail-field {
        display: grid;
        gap: 0.3rem;
        color: var(--m-muted);
        font-size: 0.85rem;
        font-weight: 600;
    }

        .menu-page .detail-field input {
            min-height: 46px;
            padding: 0.55rem 0.85rem;
            border: 1px solid var(--m-border-strong);
            border-radius: 12px;
            background: var(--m-surface);
            color: var(--m-text);
            font: inherit;
            font-size: 1rem;
        }

            .menu-page .detail-field input:focus {
                outline: none;
                border-color: var(--m-accent);
                box-shadow: 0 0 0 3px var(--m-ring);
            }

    .menu-page .pay-btn {
        width: 100%;
        min-height: 52px;
        border: none;
        border-radius: 14px;
        background: var(--m-accent);
        color: var(--m-on-accent);
        font: inherit;
        font-size: 1.05rem;
        font-weight: 700;
        cursor: pointer;
        transition: background 0.12s;
    }

        .menu-page .pay-btn:hover:not(:disabled) {
            background: var(--m-accent-hover);
            border-color: transparent;
            color: var(--m-on-accent);
        }

        .menu-page .pay-btn:disabled {
            opacity: 0.55;
            cursor: not-allowed;
        }

    .menu-page .ghost-btn {
        min-height: 40px;
        border: none;
        background: transparent;
        color: var(--m-muted);
        font: inherit;
        font-weight: 600;
        cursor: pointer;
    }

        .menu-page .ghost-btn:hover:not(:disabled) {
            background: transparent;
            border-color: transparent;
            color: var(--m-text);
            text-decoration: underline;
        }

    .menu-page .notice {
        margin: 1rem 0 0;
        padding: 0.75rem 0.9rem;
        border: 1px solid;
        border-radius: 12px;
        font-size: 0.95rem;
    }

    .menu-page .notice-error {
        background: var(--m-danger-soft);
        border-color: var(--m-danger-border);
        color: var(--m-danger-text);
    }

    /* "View order" button: reopens the drawer, and the way in on small screens */
    .menu-page .cart-fab {
        position: fixed;
        right: 1.25rem;
        bottom: 1.25rem;
        z-index: 20;
        display: inline-flex;
        align-items: center;
        gap: 1rem;
        min-height: 54px;
        padding: 0.75rem 1.4rem;
        border: none;
        border-radius: 999px;
        background: var(--m-accent);
        color: var(--m-on-accent);
        font: inherit;
        font-weight: 700;
        box-shadow: 0 10px 30px rgba(194, 65, 12, 0.35);
        cursor: pointer;
    }

        .menu-page .cart-fab:hover:not(:disabled) {
            background: var(--m-accent-hover);
            border-color: transparent;
            color: var(--m-on-accent);
        }

    .menu-page .fab-label {
        display: inline-block;
        animation: bump 0.35s ease;
    }

    @keyframes bump {
        0% {
            transform: scale(1);
        }

        40% {
            transform: scale(1.12);
        }

        100% {
            transform: scale(1);
        }
    }

    /* confirmation after an order is placed */
    .menu-page .toast {
        position: fixed;
        top: 1rem;
        right: 1rem;
        z-index: 40;
        display: flex;
        align-items: flex-start;
        gap: 0.75rem;
        max-width: min(360px, calc(100vw - 2rem));
        padding: 0.9rem 1rem;
        background: var(--m-success-soft);
        border: 1px solid var(--m-success-border);
        border-radius: 16px;
        color: var(--m-success-text);
        box-shadow: 0 10px 30px rgba(31, 35, 40, 0.18);
    }

    .menu-page .toast-text {
        display: grid;
        gap: 0.15rem;
    }

        .menu-page .toast-text a {
            color: var(--m-success-text);
            font-weight: 700;
        }

    .menu-page .toast-close {
        display: grid;
        place-items: center;
        width: 30px;
        min-height: 30px;
        padding: 0;
        border: none;
        border-radius: 50%;
        background: transparent;
        color: var(--m-success-text);
        font: inherit;
        font-size: 1.3rem;
        line-height: 1;
        cursor: pointer;
    }

        .menu-page .toast-close:hover:not(:disabled) {
            background: color-mix(in srgb, var(--m-success-text) 14%, transparent);
            border-color: transparent;
            color: var(--m-success-text);
        }

    .menu-page .scrim {
        display: none;
    }

    .sr-only {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip: rect(0 0 0 0);
    }

    /* transitions */
    .drawer-enter-active, .drawer-leave-active {
        transition: transform 0.3s cubic-bezier(0.2, 0.8, 0.2, 1), opacity 0.2s;
    }

    .drawer-enter-from, .drawer-leave-to {
        transform: translateX(105%);
        opacity: 0.6;
    }

    .fade-enter-active, .fade-leave-active {
        transition: opacity 0.25s;
    }

    .fade-enter-from, .fade-leave-to {
        opacity: 0;
    }

    .pop-enter-active, .pop-leave-active {
        transition: transform 0.22s ease, opacity 0.22s ease;
    }

    .pop-enter-from, .pop-leave-to {
        transform: translateY(14px) scale(0.96);
        opacity: 0;
    }

    .toast-enter-active, .toast-leave-active {
        transition: transform 0.25s ease, opacity 0.25s ease;
    }

    .toast-enter-from, .toast-leave-to {
        transform: translateY(-14px);
        opacity: 0;
    }

    /* wide enough: the menu makes room for the drawer instead of being covered */
    @media (min-width: 901px) {
        .menu-page.has-drawer {
            padding-right: calc(var(--drawer-w) + 1.25rem);
        }
    }

    /* tablets and below: tabs become a pill bar across the top */
    @media (max-width: 1100px) {
        .menu-page .menu-grid {
            grid-template-columns: minmax(0, 1fr);
        }

        .menu-page .categories-wrap {
            position: sticky;
            top: 0;
            z-index: 5;
            padding: 0.5rem 0;
            background: var(--m-bg);
        }

        .menu-page .categories {
            padding: 0.4rem;
            border-radius: 999px;
        }

            .menu-page .categories h2 {
                display: none;
            }

        .menu-page .cat-list {
            display: flex;
            gap: 0.35rem;
            overflow-x: auto;
            scrollbar-width: none;
        }

            .menu-page .cat-list::-webkit-scrollbar {
                display: none;
            }

        .menu-page .cat-btn {
            width: auto;
            white-space: nowrap;
            border-radius: 999px;
        }
    }

    /* small screens: the drawer covers the menu, so it sits over a dimmed backdrop */
    @media (max-width: 900px) {
        .menu-page .scrim {
            position: fixed;
            inset: 0;
            z-index: 25;
            display: block;
            background: rgba(31, 35, 40, 0.45);
        }

        .menu-page .drawer {
            width: min(92vw, 420px);
        }
    }

    @media (max-width: 700px) {
        .menu-page .cart-fab {
            right: 1rem;
            left: 1rem;
            justify-content: space-between;
        }
    }

    @media (prefers-reduced-motion: reduce) {
        .menu-page {
            transition: none;
        }

            .menu-page .skeleton, .menu-page .fab-label {
                animation: none;
            }

        .drawer-enter-active, .drawer-leave-active,
        .fade-enter-active, .fade-leave-active,
        .pop-enter-active, .pop-leave-active,
        .toast-enter-active, .toast-leave-active {
            transition: none;
        }
    }

    /* discounts */
    .menu-page .deals {
        display: flex;
        flex-wrap: wrap;
        gap: 0.6rem;
        margin: 0 0 1.25rem;
    }

    .menu-page .deal-chip {
        display: inline-flex;
        align-items: baseline;
        gap: 0.5rem;
        padding: 0.45rem 0.9rem;
        border-radius: 999px;
        background: var(--m-success-soft);
        color: var(--m-success);
        font-size: 0.9rem;
        font-weight: 700;
    }

        .menu-page .deal-chip small {
            font-weight: 600;
            opacity: 0.85;
        }

    .menu-page .tag-deal {
        background: var(--m-success-soft);
        color: var(--m-success);
    }

    .menu-page .was {
        margin-right: 0.35rem;
        color: var(--m-muted);
        font-weight: 500;
        text-decoration: line-through;
    }

    .menu-page .savings {
        margin: 1rem 0 0;
        padding: 0.6rem 0.85rem;
        border-radius: 12px;
        background: var(--m-success-soft);
        color: var(--m-success);
    }

    .menu-page .sum-row {
        display: flex;
        justify-content: space-between;
        margin: 0.15rem 0;
    }

        .menu-page .sum-row:last-child {
            font-weight: 700;
        }

    .menu-page .notice-warn {
        background: var(--m-warning-soft);
        color: var(--m-warning);
    }

    .menu-page .toast-saved {
        color: var(--m-success-text);
        font-weight: 700;
    }

    /* account links under the title */
    .menu-page .acct-bar {
        display: flex;
        justify-content: center;
        gap: 1.25rem;
    }

        .menu-page .acct-bar .acct-link {
            min-height: 0;
            padding: 0;
            border: none;
            background: none;
            color: var(--m-accent);
            font: inherit;
            font-weight: 600;
            cursor: pointer;
        }

        .menu-page .acct-bar button.acct-link:hover:not(:disabled) {
            background: none;
            border-color: transparent;
            color: var(--m-accent-hover);
            text-decoration: underline;
        }
</style>