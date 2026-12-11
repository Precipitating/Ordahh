import { ref } from 'vue'

const KEY = 'ordahh.theme'   // 'light' or 'dark'; absent means follow the device
const media = window.matchMedia('(prefers-color-scheme: dark)')

function read() {
    try {
        const saved = localStorage.getItem(KEY)
        return saved === 'light' || saved === 'dark' ? saved : 'system'
    } catch {
        return 'system'   // storage blocked: just follow the device
    }
}

const preference = ref(read())

function apply() {
    const dark = preference.value === 'dark' || (preference.value === 'system' && media.matches)
    document.documentElement.dataset.theme = dark ? 'dark' : 'light'
}

// while on "system", follow the device when it switches (for example at sunset)
media.addEventListener('change', () => {
    if (preference.value === 'system') apply()
})

export function useTheme() {
    function set(value) {
        preference.value = value
        try {
            if (value === 'system') localStorage.removeItem(KEY)
            else localStorage.setItem(KEY, value)
        } catch { /* storage blocked: the choice lasts until the page is closed */ }
        apply()
    }

    // Auto -> Dark -> Light -> Auto
    function cycle() {
        set(preference.value === 'system' ? 'dark' : preference.value === 'dark' ? 'light' : 'system')
    }

    return { preference, set, cycle }
}