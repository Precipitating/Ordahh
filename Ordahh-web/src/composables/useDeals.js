import { ref, onMounted, onUnmounted } from 'vue'

// one shared clock for every countdown on the page, so 30 menu cards do not run 30 timers
const now = ref(Date.now())
let subscribers = 0
let timer = null

export function useNow() {
    onMounted(() => {
        if (subscribers++ === 0) {
            now.value = Date.now()
            timer = setInterval(() => { now.value = Date.now() }, 15000)
        }
    })
    onUnmounted(() => {
        if (--subscribers === 0) {
            clearInterval(timer)
            timer = null
        }
    })
    return now
}

// "Ends in 42 min", "Ends in 2h 10m", or "Until Dec 20, 6:00 PM" when it is more than a day away
export function formatEnds(endsAt, nowMs) {
    if (!endsAt) return ''
    const end = new Date(endsAt).getTime()
    const diff = end - nowMs
    if (diff <= 0) return 'Ending now'

    const mins = Math.ceil(diff / 60000)
    if (mins < 60) return `Ends in ${mins} min`

    const hours = Math.floor(mins / 60)
    if (hours < 24) {
        const rest = mins % 60
        return rest === 0 ? `Ends in ${hours}h` : `Ends in ${hours}h ${rest}m`
    }

    return `Until ${new Date(endsAt).toLocaleString(undefined, {
        month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit',
    })}`
}