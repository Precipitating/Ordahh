import { defineStore } from 'pinia'
import { ref, computed } from 'vue'
import { API_URL, readError } from '../api'

const TOKEN_KEY = 'ordahh.customer.token'
const EXPIRY_KEY = 'ordahh.customer.expiry'
const PROFILE_KEY = 'ordahh.customer.profile'

function loadProfile() {
    try {
        return JSON.parse(localStorage.getItem(PROFILE_KEY) ?? 'null')
    } catch {
        return null
    }
}

// Customer accounts. Separate from the staff auth store, so both can exist in one browser.
export const useCustomerStore = defineStore('customer', () => {
    const token = ref(localStorage.getItem(TOKEN_KEY))
    const expiry = ref(localStorage.getItem(EXPIRY_KEY))
    const profile = ref(loadProfile())

    const isLoggedIn = computed(() =>
        !!token.value && !!expiry.value && new Date(expiry.value).getTime() > Date.now()
    )

    function setProfile(value) {
        profile.value = value
        localStorage.setItem(PROFILE_KEY, JSON.stringify(value))
    }

    // data is the API's { token, expiryTime, profile }
    function setSession(data) {
        token.value = data.token
        expiry.value = data.expiryTime
        localStorage.setItem(TOKEN_KEY, data.token)
        localStorage.setItem(EXPIRY_KEY, data.expiryTime)
        setProfile(data.profile)
    }

    function logout() {
        token.value = null
        expiry.value = null
        profile.value = null
        localStorage.removeItem(TOKEN_KEY)
        localStorage.removeItem(EXPIRY_KEY)
        localStorage.removeItem(PROFILE_KEY)
    }

    async function authenticate(path, body) {
        const response = await fetch(`${API_URL}/api/account/${path}`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(body),
        })

        if (response.status === 401) throw new Error('Invalid email or password.')
        if (response.status === 429) throw new Error('Too many attempts. Try again in a minute.')
        if (!response.ok) throw new Error(await readError(response, 'Something went wrong. Please try again.'))

        setSession(await response.json())
    }

    const login = (email, password) => authenticate('login', { email, password })
    const register = (email, password, displayName) =>
        authenticate('register', { email, password, displayName })

    // keeps the cached name and "verified" flag fresh
    async function refreshProfile() {
        if (!isLoggedIn.value) return

        const response = await fetch(`${API_URL}/api/account/me`, {
            headers: { Authorization: `Bearer ${token.value}` },
        })
        if (response.status === 401) logout()
        else if (response.ok) setProfile(await response.json())
    }

    return { token, profile, isLoggedIn, setSession, setProfile, logout, login, register, refreshProfile }
})