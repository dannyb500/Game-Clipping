#pragma once
#include "AudioEncoder.h"   // for AudioPacket
#include <deque>
#include <vector>
#include <mutex>

// Holds the most recent AAC packets
class AudioBuffer
{
public:
    void SetMaxDuration(LONGLONG duration100ns)
    {
        std::lock_guard<std::mutex> g(m_lock);
        m_maxDuration = duration100ns;
    }

    void Push(AudioPacket&& p)
    {
        std::lock_guard<std::mutex> g(m_lock);
        m_packets.push_back(std::move(p));
        while (!m_packets.empty() && m_packets.back().time - m_packets.front().time > m_maxDuration)
            m_packets.pop_front();
    }

    // Copies of the packets that start between 'from' and 'to'
    std::vector<AudioPacket> Range(LONGLONG from, LONGLONG to)
    {
        std::lock_guard<std::mutex> g(m_lock);
        std::vector<AudioPacket> out;
        for (const auto& p : m_packets)
            if (p.time >= from && p.time < to) out.push_back(p);
        return out;
    }

    double Seconds()
    {
        std::lock_guard<std::mutex> g(m_lock);
        return m_packets.empty() ? 0.0 : (m_packets.back().time - m_packets.front().time) / 1e7;
    }

    void Clear()
    {
        std::lock_guard<std::mutex> g(m_lock);
        m_packets.clear();
    }

private:
    std::mutex              m_lock;
    std::deque<AudioPacket> m_packets;
    LONGLONG                m_maxDuration = 35LL * 10'000'000;
};