#pragma once
#include "Encoder.h"   // for EncodedPacket
#include <deque>
#include <vector>
#include <mutex>

// Holds the most recent encoded packets, always starting on a keyframe
class PacketBuffer
{
public:
    void SetMaxDuration(LONGLONG duration100ns)
    {
        std::lock_guard<std::mutex> g(m_lock);
        m_maxDuration = duration100ns;
    }

    void Push(EncodedPacket&& p)
    {
        std::lock_guard<std::mutex> g(m_lock);

        // Wait for a keyframe before storing anything
        if (m_packets.empty() && !p.keyframe) return;

        m_bytes += p.data.size();
        m_packets.push_back(std::move(p));
        Trim();
    }

    // Copy of everything buffered (used when saving)
    std::vector<EncodedPacket> Snapshot()
    {
        std::lock_guard<std::mutex> g(m_lock);
        return std::vector<EncodedPacket>(m_packets.begin(), m_packets.end());
    }

    double Seconds()
    {
        std::lock_guard<std::mutex> g(m_lock);
        return m_packets.empty() ? 0.0 : (EndTime() - m_packets.front().time) / 1e7;
    }

    size_t Bytes()
    {
        std::lock_guard<std::mutex> g(m_lock);
        return m_bytes;
    }

    void Clear()
    {
        std::lock_guard<std::mutex> g(m_lock);
        m_packets.clear();
        m_bytes = 0;
    }

private:
    LONGLONG EndTime() const
    {
        const auto& last = m_packets.back();
        return last.time + last.duration;
    }

    // Drop the oldest keyframe-group while the rest still covers maxDuration
    void Trim()
    {
        while (true)
        {
            // find the second keyframe (start of the next group)
            size_t next = 0;
            for (size_t i = 1; i < m_packets.size(); i++)
                if (m_packets[i].keyframe) { next = i; break; }
            if (next == 0) return; // only one group, keep it

            // would the buffer still be long enough without the first group?
            if (EndTime() - m_packets[next].time < m_maxDuration) return;

            for (size_t i = 0; i < next; i++) m_bytes -= m_packets[i].data.size();
            m_packets.erase(m_packets.begin(), m_packets.begin() + next);
        }
    }

    std::mutex                m_lock;
    std::deque<EncodedPacket> m_packets;
    LONGLONG                  m_maxDuration = 30LL * 10'000'000;
    size_t                    m_bytes = 0;
};