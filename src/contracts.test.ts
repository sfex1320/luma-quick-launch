import { describe, it, expect } from 'vitest';
import { StateSchema, HostEventSchema, resultSchemas, LaunchCommandSchema, ItemSchema } from './contracts';
import { initialState } from './data';
describe('boundary validation', () => {
  it('strips retired geometry and rejects retired activation status events', () => {
    expect(HostEventSchema.parse({event:'window.visibility',data:{visible:true,placement:'bottom',anchorPercent:3}})).toEqual({event:'window.visibility',data:{visible:true}});
    expect(HostEventSchema.safeParse({event:'activation.status',data:{placement:'taskbar-left',active:false,message:'old'}}).success).toBe(false);
  });
  it('keeps location verification metadata while accepting legacy replies', () => {
    for (const value of [{ accepted: true }, { accepted: true, openingResult: null, verified: false }, { accepted: true, openingResult: 'newTab', verified: true }])
      expect(resultSchemas['shell.openLocation'].parse(value)).toEqual(value);
    expect(resultSchemas['shell.openLocation'].safeParse({ accepted: true, openingResult: 'guessed' }).success).toBe(false);
  });
  it('matches native URL and embedded icon validation before saving', () => {
    const base = { id: 'web', name: 'site', path: 'https://example.com/', kind: 'url' };
    expect(ItemSchema.safeParse(base).success).toBe(true);
    for (const path of ['https://example.com/a b', 'https://example.com/"x', 'https://example.com/\\x', 'file:///C:/x']) expect(ItemSchema.safeParse({ ...base, path }).success).toBe(false);
    expect(ItemSchema.safeParse({ ...base, websiteIcon: 'data:image/png;base64,AA==' }).success).toBe(false);
    const png = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==';
    expect(ItemSchema.safeParse({ ...base, websiteIcon: png }).success).toBe(true);
    expect(ItemSchema.safeParse({ ...base, kind: 'file', websiteIcon: png }).success).toBe(false);
  });
  it('preserves literal manual commands and validates working-directory controls', () => {
    const launch = { command: 'echo hello ', workingDirectory: 'C:\\Projects\\Repo' };
    expect(LaunchCommandSchema.parse(launch)).toEqual(launch);
    for (const command of ['', ' ', 'echo ok\nexit', 'x'.repeat(1001)]) expect(LaunchCommandSchema.safeParse({ ...launch, command }).success).toBe(false);
    for (const workingDirectory of ['relative', 'C:\\repo\nother', 'C:\\repo\0other']) expect(LaunchCommandSchema.safeParse({ ...launch, workingDirectory }).success).toBe(false);
  });
  it('rejects duplicate project identities', () => {
    const state = structuredClone(initialState); state.projects.push(state.projects[0]);
    expect(StateSchema.safeParse(state).success).toBe(false);
  });
  it('rejects out-of-range appearance and empty primary item', () => {
    const state = structuredClone(initialState); state.preferences.width = 10;
    expect(StateSchema.safeParse(state).success).toBe(false);
    state.preferences.width = 640; state.projects[0].items = [];
    expect(StateSchema.safeParse(state).success).toBe(false);
  });
  it('rejects malformed native response and events', () => {
    expect(resultSchemas['shell.openItem'].safeParse({ accepted: 'yes' }).success).toBe(false);
    expect(HostEventSchema.safeParse({ event: 'window.visibility', data: { visible: 'false' } }).success).toBe(false);
  });
  it('accepts cancelled folder picker as null', () => expect(resultSchemas['shell.pickFolder'].safeParse(null).success).toBe(true));
  it('preserves visibility generations and rejects invalid sequence numbers', () => {
    const event = { event: 'window.visibility', data: { visible: true, visibilityId: 23 } };
    expect(HostEventSchema.parse(event)).toEqual(event);
    for (const visibilityId of [-1, 0.1, Number.MAX_SAFE_INTEGER + 1, '23']) {
      expect(HostEventSchema.safeParse({ ...event, data: { visible: true, visibilityId } }).success).toBe(false);
    }
    expect(HostEventSchema.safeParse({ event: 'window.visibility', data: { visible: false } }).success).toBe(true);
  });
});
