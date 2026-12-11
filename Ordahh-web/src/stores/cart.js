import { defineStore } from 'pinia'
import { ref, computed } from 'vue'
import { useNow, formatEnds } from '../composables/useDeals'

const MAX_PER_ITEM = 10

// money maths in whole cents, so totals match the server and never show 0.1 + 0.2 problems
const cents = (n) => Math.round(Number(n) * 100)
const dollars = (c) => `$${(c / 100).toFixed(2)}`

function dealFields(menuItem) {
    return {
        originalPrice: menuItem.originalPrice ?? null,
        discountName: menuItem.discountName ?? null,
        discountLabel: menuItem.discountLabel ?? null,
        discountEndsAt: menuItem.discountEndsAt ?? null,
    }
}

export const useCartStore = defineStore('cart', () => {
    const items = ref([])
    const priceNotice = ref('')

    const totalItems = computed(() =>
        items.value.reduce((sum, i) => sum + i.quantity, 0)
    )

    // what the customer pays
    const total = computed(() =>
        items.value.reduce((sum, i) => sum + cents(i.price) * i.quantity, 0) / 100
    )

    // what it would cost without discounts
    const subtotal = computed(() =>
        items.value.reduce((sum, i) => sum + cents(i.originalPrice ?? i.price) * i.quantity, 0) / 100
    )

    const savings = computed(() =>
        items.value.reduce(
            (sum, i) => i.originalPrice != null
                ? sum + (cents(i.originalPrice) - cents(i.price)) * i.quantity
                : sum,
            0
        ) / 100
    )

    function add(menuItem) {
        const max = menuItem.maxPerOrder ?? MAX_PER_ITEM
        const existing = items.value.find(i => i.id === menuItem.id)
        if (existing) {
            if (existing.quantity >= existing.max) return
            existing.quantity++
        } else {
            items.value.push({
                id: menuItem.id,
                name: menuItem.name,
                price: menuItem.price,
                ...dealFields(menuItem),
                quantity: 1,
                max,
                unavailable: false
            })
        }
    }

    // Sync cart items with the menu: availability, max quantity, and current prices
    function syncWithMenu(menu) {
        const byId = new Map(menu.flatMap(c => c.items).map(i => [i.id, i]))
        const changes = []

        for (const line of items.value) {
            const item = byId.get(line.id)

            if (!item || !item.isAvailable) {
                line.unavailable = true
                continue
            }

            line.unavailable = false
            line.lowStock = item.lowStock
            line.max = item.maxPerOrder ?? MAX_PER_ITEM
            if (line.quantity > line.max) line.quantity = line.max

            // a discount started or ended since the item was added
            if (cents(item.price) !== cents(line.price)) {
                changes.push(`${line.name} from ${dollars(cents(line.price))} to ${dollars(cents(item.price))}`)
                line.price = item.price
            }
            Object.assign(line, dealFields(item))
        }

        if (changes.length > 0) {
            priceNotice.value = `Prices changed: ${changes.join('; ')}.`
        }
    }

    function dismissPriceNotice() {
        priceNotice.value = ''
    }

    function setQuantity(id, quantity) {
        if (quantity <= 0) {
            items.value = items.value.filter(i => i.id !== id)
            return
        }
        const item = items.value.find(i => i.id === id)
        if (!item || quantity > item.max) return
        item.quantity = quantity
    }

    function clear() {
        items.value = []
        priceNotice.value = ''
    }

    return {
        items, totalItems, total, subtotal, savings, priceNotice,
        add, setQuantity, clear, dismissPriceNotice, MAX_PER_ITEM, syncWithMenu,
    }
})